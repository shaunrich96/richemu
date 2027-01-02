// Runs xemu's Xbox without xemu's window: this takes the place of xemu's own ui/xemu.c and everything around it.
// Like xemu, which it follows (Copyright (C) 2020-2025 Matt Borgerson), it is under the GPL, version 2 or later.
//
// The console runs on QEMU's threads, in real time. RichEMU's frames set the pace of the screen: each one is a vertical
// blank. When no frame has been asked for in a while (a menu is open) the console is stopped until the next one.
#include "qemu/osdep.h"
#include "qemu/main-loop.h"
#include "qemu/option.h"
#include "qemu/cutils.h"
#include "qemu/config-file.h"
#include "qemu/thread.h"
#include "qemu/units.h"
#include "qemu/yank.h"
#include "qapi/error.h"
#include "qapi/qapi-commands-block.h"
#include "qobject/qdict.h"
#include "qobject/qjson.h"
#include "block/block.h"
#include "block/snapshot.h"
#include "exec/cpu-common.h"
#include "hw/qdev-core.h"
#include "hw/xbox/smbus.h"
#include "io/channel-buffer.h"
#include "migration/global_state.h"
#include "migration/migration.h"
#include "migration/qemu-file.h"
#include "migration/savevm.h"
#include "monitor/qdev.h"
#include "system/block-backend.h"
#include "system/runstate.h"
#include "system/system.h"
#include "ui/console.h"
#include "ui/xemu-input.h"
#include "ui/xemu-notifications.h"
#include "ui/xemu-settings.h"
#include "ui/xemu-widescreen.h"
#include "hw/xbox/nv2a/nv2a.h"
#include "machine.h"

void tcg_register_init_ctx(void);
int rich_savevm_state(QEMUFile *f, Error **errp);
void rich_no_renderer(void);
int rich_apu_queued(void);

struct config g_config;

static QemuSemaphore ready;
static bool made, broken, ended, stopped; // stopped: by us, because no frames were asked for
static int64_t next_blank, last_frame;
static bool in_frame;
static DisplayChangeListener screen;
static DisplaySurface *surface;
static ControllerState pads[4];
static char *disc_file, *disk_file;
#define BLANK_NS 16666666LL

static void lock(void)
{
    qemu_mutex_lock_main_loop();
    bql_lock();
}

static void unlock(void)
{
    bql_unlock();
    qemu_mutex_unlock_main_loop();
}

static bool fail(Error *err)
{
    rich_xbox_error(error_get_pretty(err));
    error_free(err);
    return false;
}

// ---- What the rest of xemu asks its window for

void xemu_queue_error_message(const char *msg) { rich_xbox_error(msg); }
void xemu_queue_notification(const char *msg) { fprintf(stderr, "%s\n", msg); }

const char *xemu_settings_get_default_eeprom_path(void) { return g_config.sys.files.eeprom_path; }
const char *xemu_settings_get_base_path(void) { return ""; }

void xemu_snapshots_save_extra_data(QEMUFile *f) {}
bool xemu_snapshots_offset_extra_data(QEMUFile *f) { return true; }
void xemu_snapshots_mark_dirty(void) {}

// The graphics thread can't start: no Vulkan, or too little of it. xemu would close the whole program.
void rich_no_renderer(void)
{
    rich_xbox_error("Xbox games need a graphics card and driver with Vulkan support.");
    qatomic_set(&broken, true);
    qemu_sem_post(&ready);
    for (;;) g_usleep(G_USEC_PER_SEC);
}

// ---- Controllers

int xemu_input_get_test_mode(void) { return 0; }

ControllerState *xemu_input_get_bound(int index) { return &pads[index]; }

void xemu_input_update_controller(ControllerState *state)
{
    RichXboxPad pad;
    rich_xbox_pad(state - pads, &pad);
    state->buttons = pad.buttons;
    memcpy(state->axis, pad.axes, sizeof(pad.axes));
}

void xemu_input_update_rumble(ControllerState *state) { rich_xbox_rumble(state - pads, state->rumble_l, state->rumble_r); }

static void add_device(const char *driver, const char *port, int player)
{
    QDict *dict = qdict_new();
    qdict_put_str(dict, "driver", driver);
    qdict_put_str(dict, "port", port);
    if (player < 0) {
        qdict_put_int(dict, "ports", 3);
    } else {
        qdict_put_int(dict, "index", player);
    }
    QemuOpts *opts = qemu_opts_from_qdict(qemu_find_opts("device"), dict, &error_abort);
    DeviceState *device = qdev_device_add(opts, &error_abort);
    qobject_unref(dict);
    pads[MAX(player, 0)].device = device;
    object_unref(OBJECT(device));
}

static void plug(int player)
{
    static const int sockets[4] = { 3, 4, 1, 2 }; // how the console's four sockets are wired
    if (pads[player].bound) return;
    char port[16];
    snprintf(port, sizeof(port), "1.%d", sockets[player]);
    add_device("usb-hub", port, -1); // a controller is a hub, with the buttons in its first socket
    snprintf(port, sizeof(port), "1.%d.1", sockets[player]);
    add_device(DRIVER_S, port, player);
    pads[player].bound = 1;
}

void rich_machine_plug(int player)
{
    lock();
    plug(player);
    unlock();
}

unsigned rich_machine_pads(void)
{
    unsigned mask = 0;
    for (int i = 0; i < 4; i++) mask |= pads[i].bound ? 1u << i : 0;
    return mask;
}

// ---- The screen

static void switch_surface(DisplayChangeListener *dcl, DisplaySurface *new_surface) { surface = new_surface; }

// Anything else, QEMU converts.
static bool check_format(DisplayChangeListener *dcl, pixman_format_code_t format) { return format == PIXMAN_x8r8g8b8; }

static const DisplayChangeListenerOps screen_ops = {
    .dpy_name = "richemu",
    .dpy_gfx_switch = switch_surface,
    .dpy_gfx_check_format = check_format,
};

static void early_init(DisplayOptions *o) {}

static void display_init(DisplayState *ds, DisplayOptions *o)
{
    screen.ops = &screen_ops;
    screen.con = qemu_console_lookup_by_index(0);
    register_displaychangelistener(&screen);
}

static QemuDisplay display = { .type = DISPLAY_TYPE_XEMU, .early_init = early_init, .init = display_init };
static void register_display(void) { qemu_display_register(&display); }
type_init(register_display);

// Pictures that the processor drew. The graphics chip's own arrive through rich_xbox_picture from the Vulkan renderer.
static void show_memory_picture(void)
{
    lock();
    if (surface) rich_xbox_picture(surface_data(surface), surface_width(surface), surface_height(surface), surface_stride(surface));
    unlock();
}

// ---- Running

static bool has_ended(void) { return qatomic_read(&ended) || qatomic_read(&broken); }
bool rich_machine_running(void) { return !has_ended(); }
bool rich_machine_wide(void) { return xemu_get_widescreen(); }

static void *machine_thread(void *opaque)
{
    char *argv[] = { (char *)"richemu", NULL };
    qemu_init(1, argv);
    plug(0);
    qemu_sem_post(&ready);
    qemu_main_loop();
    bdrv_flush_all();
    qatomic_set(&ended, true);
    bql_unlock();
    qemu_mutex_unlock_main_loop();
    return NULL;
}

static void *idle_thread(void *opaque)
{
    for (;;) {
        g_usleep(50 * 1000);
        if (has_ended()) return NULL;
        if (!qatomic_read(&in_frame) && !qatomic_read(&stopped) && g_get_monotonic_time() - qatomic_read(&last_frame) > 300 * 1000) {
            lock();
            if (!qatomic_read(&in_frame) && runstate_is_running()) {
                vm_stop(RUN_STATE_PAUSED);
                qatomic_set(&stopped, true);
            }
            unlock();
        }
    }
}

// Some disc images hold the whole disc, with the part that DVD players see in front of the game.
static char *disc_source(const char *file)
{
    static const int64_t starts[] = { 0, 0x18300000, 0x0FD90000, 0x02080000 };
    char *result = NULL;
    FILE *f = qemu_fopen(file, "rb");
    for (int i = 0; f && i < ARRAY_SIZE(starts) && !result; i++) {
        char magic[20];
        if (fseeko(f, starts[i] + 0x10000, SEEK_SET) == 0 && fread(magic, 1, 20, f) == 20 && !memcmp(magic, "MICROSOFT*XBOX*MEDIA", 20) && i) {
            QDict *dict = qdict_new(), *inner = qdict_new();
            qdict_put_str(inner, "driver", "file");
            qdict_put_str(inner, "filename", file);
            qdict_put_str(dict, "driver", "raw");
            qdict_put_int(dict, "offset", starts[i]);
            qdict_put(dict, "file", inner);
            GString *json = qobject_to_json(QOBJECT(dict));
            result = g_strdup_printf("json:%s", json->str);
            g_string_free(json, true);
            qobject_unref(dict);
        }
    }
    if (f) fclose(f);
    return result ? result : g_strdup(file);
}

static BlockBackend *drive(const char *name) { return blk_by_name(name); }

static bool change_disc(const char *file, Error **errp)
{
    Error *err = NULL;
    g_autofree char *source = disc_source(file);
    xbox_smc_eject_button();
    qmp_blockdev_change_medium("ide0-cd1", NULL, source, "raw", true, true, false, 0, &err);
    xbox_smc_update_tray_state();
    if (err) {
        error_propagate(errp, err);
        return false;
    }
    return true;
}

bool rich_machine_start(const RichXbox *xbox)
{
    static bool thread_ready;
    if (broken || ended) {
        rich_xbox_error("The Xbox has to be started again. Close this game and open it once more.");
        return false;
    }
    if (made) {
        if (strcmp(disk_file, xbox->disk)) {
            rich_xbox_error("Another Xbox game is still open.");
            return false;
        }
        lock();
        Error *err = NULL;
        bool changed = !strcmp(disc_file, xbox->disc) || change_disc(xbox->disc, &err);
        if (changed) {
            g_free(disc_file);
            disc_file = g_strdup(xbox->disc);
            nv2a_set_surface_scale_factor(xbox->scale);
            qemu_system_reset(SHUTDOWN_CAUSE_HOST_QMP_SYSTEM_RESET);
        }
        unlock();
        next_blank = 0;
        return changed || fail(err);
    }

    disc_file = g_strdup(xbox->disc);
    disk_file = g_strdup(xbox->disk);
    g_config.general.skip_boot_anim = true;
    g_config.display.renderer = CONFIG_DISPLAY_RENDERER_VULKAN;
    g_config.display.vulkan.force_physical_device = "";
    g_config.display.quality.surface_scale = xbox->scale;
    g_config.audio.volume_limit = 1;
    g_config.audio.hrtf = true;
    g_config.net.backend = CONFIG_NET_BACKEND_NAT;
    g_config.sys.avpack = CONFIG_SYS_AVPACK_HDTV;
    g_config.sys.files.bootrom_path = strdup(xbox->boot);
    g_config.sys.files.flashrom_path = strdup(xbox->bios);
    g_config.sys.files.eeprom_path = strdup(xbox->eeprom);
    g_config.sys.files.hdd_path = strdup(xbox->disk);
    g_config.sys.files.dvd_path = strdup(disc_source(xbox->disc));
    g_config.perf.hard_fpu = true;
    g_config.perf.cache_shaders = true;

    made = true;
    qemu_sem_init(&ready, 0);
    QemuThread thread;
    qemu_thread_create(&thread, "xbox", machine_thread, NULL, QEMU_THREAD_DETACHED);
    qemu_sem_wait(&ready);
    if (qatomic_read(&broken)) return false;
    if (!thread_ready) {
        tcg_register_init_ctx();
        qemu_set_current_aio_context(qemu_get_aio_context());
        thread_ready = true;
    }
    last_frame = g_get_monotonic_time();
    qemu_thread_create(&thread, "xbox-idle", idle_thread, NULL, QEMU_THREAD_DETACHED);
    return true;
}

void rich_machine_frame(void)
{
    if (has_ended()) return;
    qatomic_set(&in_frame, true);
    if (!runstate_is_running()) {
        lock();
        if (runstate_check(RUN_STATE_PAUSED)) vm_start();
        unlock();
        qatomic_set(&stopped, false);
        next_blank = 0;
    }
    // Never faster than the console: it would only see more vertical blanks than time.
    int64_t now = g_get_monotonic_time() * 1000;
    if (now < next_blank) g_usleep((next_blank - now) / 1000);
    now = g_get_monotonic_time() * 1000;
    next_blank = (next_blank && now - next_blank < 2 * BLANK_NS ? next_blank : now) + BLANK_NS;

    lock();
    graphic_hw_update(screen.con);
    unlock();
    if (nv2a_get_framebuffer_surface()) {
        nv2a_release_framebuffer_surface(); // rich_xbox_picture has been called
    } else {
        show_memory_picture();
    }
    qatomic_set(&last_frame, g_get_monotonic_time());
    qatomic_set(&in_frame, false);
}

void rich_machine_pause(void)
{
    if (!made || has_ended()) return;
    lock();
    if (runstate_is_running()) vm_stop(RUN_STATE_PAUSED); // also writes the disk's last changes
    unlock();
    qatomic_set(&stopped, true);
}

void rich_machine_reset(void)
{
    lock();
    qemu_system_reset(SHUTDOWN_CAUSE_HOST_QMP_SYSTEM_RESET);
    unlock();
}

uint32_t rich_machine_read(uint32_t address, uint8_t *data, uint32_t size)
{
    uint64_t memory = 64 * MiB;
    if (!made || has_ended() || address >= memory) return 0;
    size = MIN(size, memory - address);
    lock();
    cpu_physical_memory_read(address, data, size);
    unlock();
    return size;
}

// ---- Save states
// A state is the machine, as QEMU writes it when it moves one to another computer, and the name of a snapshot of the
// console's disk, which stays in the disk's file. The console keeps parts of its disk in memory, so the two belong together.

typedef struct StateHeader {
    char magic[8];
    uint32_t pads, reserved;
    char snapshot[32];
} StateHeader;
static const char state_magic[8] = "RICHXB01";

static bool take_snapshot(char *name, size_t size, Error **errp)
{
    BlockDriverState *bs = blk_bs(drive("ide0-hd0"));
    QEMUSnapshotInfo info = { 0 };
    int64_t now = g_get_real_time();
    snprintf(name, size, "state-%" PRIx64, (uint64_t)now);
    pstrcpy(info.name, sizeof(info.name), name);
    info.date_sec = now / G_USEC_PER_SEC;
    info.vm_clock_nsec = qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL);
    GRAPH_RDLOCK_GUARD_MAINLOOP();
    int result = bdrv_snapshot_create(bs, &info);
    if (result < 0) error_setg_errno(errp, -result, "The console's disk could not be saved");
    return result >= 0;
}

void *rich_machine_save(size_t *size)
{
    if (!made || has_ended()) return NULL;
    Error *err = NULL;
    void *data = NULL;
    lock();
    bool running = runstate_is_running();
    global_state_store();
    // From a pause the devices have to be told again: the graphics chip only then writes its pictures to memory.
    if (running) vm_stop(RUN_STATE_SAVE_VM);
    else vm_state_notify(false, RUN_STATE_SAVE_VM);
    bdrv_drain_all_begin();

    StateHeader header = { .pads = rich_machine_pads() };
    memcpy(header.magic, state_magic, sizeof(state_magic));
    QIOChannelBuffer *buffer = qio_channel_buffer_new(80 * MiB);
    QEMUFile *f = qemu_file_new_output(QIO_CHANNEL(buffer));
    int result = rich_savevm_state(f, &err);
    if (qemu_fflush(f) < 0 && result >= 0) {
        error_setg(&err, "The console's memory could not be saved");
        result = -1;
    }
    if (result >= 0 && take_snapshot(header.snapshot, sizeof(header.snapshot), &err)) {
        *size = sizeof(header) + buffer->usage;
        data = malloc(*size);
        memcpy(data, &header, sizeof(header));
        memcpy((char *)data + sizeof(header), buffer->data, buffer->usage);
    }
    qemu_fclose(f);
    object_unref(OBJECT(buffer));
    bdrv_drain_all_end();
    if (running) vm_start();
    unlock();
    if (err) fail(err);
    return data;
}

static bool load(const StateHeader *header, const uint8_t *data, size_t size, Error **errp)
{
    BlockDriverState *bs = blk_bs(drive("ide0-hd0"));
    MigrationIncomingState *incoming = migration_incoming_get_current();
    {
        QEMUSnapshotInfo info;
        GRAPH_RDLOCK_GUARD_MAINLOOP();
        if (bdrv_snapshot_find(bs, &info, header->snapshot) < 0) {
            error_setg(errp, "The part of this save state that is kept on the console's disk is gone.");
            return false;
        }
    }
    if (bdrv_snapshot_goto(bs, header->snapshot, errp) < 0) return false;
    qemu_system_reset(SHUTDOWN_CAUSE_SNAPSHOT_LOAD);
    for (int i = 0; i < 4; i++) if (header->pads & (1u << i)) plug(i);

    QIOChannelBuffer *buffer = qio_channel_buffer_new(size);
    memcpy(buffer->data, data, size);
    buffer->usage = size;
    QEMUFile *f = qemu_file_new_input(QIO_CHANNEL(buffer));
    object_unref(OBJECT(buffer));
    if (!yank_register_instance(MIGRATION_YANK_INSTANCE, errp)) {
        qemu_fclose(f);
        return false;
    }
    incoming->from_src_file = f;
    int result = qemu_loadvm_state(f, errp);
    migration_incoming_state_destroy(); // closes f
    if (result < 0 && !*errp) error_setg(errp, "This save state is damaged.");
    return result >= 0;
}

bool rich_machine_load(const void *data, size_t size)
{
    StateHeader header;
    if (!made || has_ended()) return false;
    if (size > sizeof(header)) memcpy(&header, data, sizeof(header));
    if (size <= sizeof(header) || memcmp(header.magic, state_magic, sizeof(state_magic))) {
        rich_xbox_error("This is not an Xbox save state.");
        return false;
    }
    header.snapshot[sizeof(header.snapshot) - 1] = 0;
    Error *err = NULL;
    lock();
    bool running = runstate_is_running();
    vm_stop(RUN_STATE_RESTORE_VM);
    bdrv_drain_all_begin();
    bool loaded = load(&header, (const uint8_t *)data + sizeof(header), size - sizeof(header), &err);
    bdrv_drain_all_end();
    if (running) vm_start();
    else runstate_set(RUN_STATE_PAUSED);
    unlock();
    return loaded || fail(err);
}

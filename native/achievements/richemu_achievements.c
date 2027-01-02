/* A flat interface over rc_client, so the C# side needs no copies of its structures. */
#include <rc_client.h>
#include <rc_consoles.h>
#include <rc_hash.h>
#include <stdlib.h>
#include <string.h>

#if defined(_WIN32)
  #define API __declspec(dllexport)
#else
  #define API __attribute__((visibility("default")))
#endif

typedef uint32_t (*read_fn)(uint32_t address, uint8_t* buffer, uint32_t size);
typedef void (*request_fn)(const char* url, const char* post, const char* content_type, void* reply_to);
typedef void (*done_fn)(int request, int result, const char* error);
typedef void (*event_fn)(uint32_t type, uint32_t id, const char* title, const char* text, const char* picture, uint32_t points);
typedef void (*item_fn)(uint32_t id, const char* title, const char* description, const char* picture, uint32_t points,
                        int unlocked, int64_t unlock_time, float percent, const char* progress, float rarity);

typedef struct { rc_client_server_callback_t callback; void* data; } reply;

static rc_client_t* client;
static read_fn on_read;
static request_fn on_request;
static done_fn on_done;
static event_fn on_event;

static uint32_t read_memory(uint32_t address, uint8_t* buffer, uint32_t size, rc_client_t* c) { (void)c; return on_read(address, buffer, size); }

static void server_call(const rc_api_request_t* request, rc_client_server_callback_t callback, void* data, rc_client_t* c) {
  reply* r = malloc(sizeof(reply));
  (void)c;
  if(!r) return;
  r->callback = callback, r->data = data;
  on_request(request->url, request->post_data, request->content_type, r);
}

static void finished(int result, const char* error, rc_client_t* c, void* data) { (void)c; on_done((int)(intptr_t)data, result, error ? error : ""); }

static void handle_event(const rc_client_event_t* e, rc_client_t* c) {
  (void)c;
  if(e->achievement) {
    int locked = e->type != RC_CLIENT_EVENT_ACHIEVEMENT_TRIGGERED;
    on_event(e->type, e->achievement->id, e->achievement->title, locked && e->achievement->measured_progress[0] ? e->achievement->measured_progress : e->achievement->description,
             locked ? e->achievement->badge_locked_url : e->achievement->badge_url, e->achievement->points);
  } else if(e->leaderboard_scoreboard && e->leaderboard) {
    on_event(e->type, e->leaderboard->id, e->leaderboard->title, e->leaderboard_scoreboard->submitted_score, "", e->leaderboard_scoreboard->new_rank);
  } else if(e->leaderboard) {
    on_event(e->type, e->leaderboard->id, e->leaderboard->title, e->leaderboard->tracker_value, "", 0);
  } else if(e->leaderboard_tracker) {
    on_event(e->type, e->leaderboard_tracker->id, "", e->leaderboard_tracker->display, "", 0);
  } else if(e->server_error) {
    on_event(e->type, e->server_error->related_id, "", e->server_error->error_message, "", 0);
  } else on_event(e->type, 0, "", "", "", 0);
}

API void ra_open(read_fn read, request_fn request, done_fn done, event_fn event, const char* host) {
  on_read = read, on_request = request, on_done = done, on_event = event;
  client = rc_client_create(read_memory, server_call);
  rc_client_set_event_handler(client, handle_event);
  rc_client_set_hardcore_enabled(client, 0); /* softcore only until RetroAchievements approves RichEMU */
  if(host && host[0]) rc_client_set_host(client, host);
}

/* Lets the app supply files, so compressed discs can be read as plain ones. */
API void ra_set_files(rc_hash_filereader_open_file_handler open, rc_hash_filereader_seek_handler seek, rc_hash_filereader_tell_handler tell,
                      rc_hash_filereader_read_handler read, rc_hash_filereader_close_file_handler close) {
  rc_hash_callbacks_t callbacks;
  memset(&callbacks, 0, sizeof(callbacks));
  callbacks.filereader.open = open, callbacks.filereader.seek = seek, callbacks.filereader.tell = tell;
  callbacks.filereader.read = read, callbacks.filereader.close = close;
  rc_hash_get_default_cdreader(&callbacks.cdreader);
  rc_client_set_hash_callbacks(client, &callbacks);
}

API void ra_close(void) { if(client) rc_client_destroy(client); client = NULL; }

API void ra_reply(void* reply_to, const char* body, size_t size, int status) {
  reply* r = reply_to;
  rc_api_server_response_t response = {body, size, status};
  if(client) r->callback(&response, r->data);
  free(r);
}

API size_t ra_user_agent(char* buffer, size_t size) { return rc_client_get_user_agent_clause(client, buffer, size); }
API void ra_login_password(int id, const char* user, const char* password) { rc_client_begin_login_with_password(client, user, password, finished, (void*)(intptr_t)id); }
API void ra_login_token(int id, const char* user, const char* token) { rc_client_begin_login_with_token(client, user, token, finished, (void*)(intptr_t)id); }
API void ra_logout(void) { rc_client_logout(client); }

API int ra_user(const char** name, const char** token, uint32_t* score, const char** picture) {
  const rc_client_user_t* user = rc_client_get_user_info(client);
  if(!user) return 0;
  *name = user->display_name, *token = user->token, *score = user->score_softcore, *picture = user->avatar_url;
  return 1;
}

API void ra_load(int id, int system, const char* path, const uint8_t* data, size_t size) {
  static const uint32_t consoles[] = {RC_CONSOLE_NINTENDO, RC_CONSOLE_SUPER_NINTENDO, RC_CONSOLE_MEGA_DRIVE, RC_CONSOLE_NINTENDO_64, RC_CONSOLE_PSP,
    RC_CONSOLE_GAMEBOY, RC_CONSOLE_GAMEBOY_COLOR, RC_CONSOLE_GAMEBOY_ADVANCE, RC_CONSOLE_NINTENDO_DS, RC_CONSOLE_PLAYSTATION,
    RC_CONSOLE_SATURN, RC_CONSOLE_DREAMCAST, RC_CONSOLE_GAMECUBE, RC_CONSOLE_XBOX};
  rc_client_begin_identify_and_load_game(client, consoles[system], path, data, size, finished, (void*)(intptr_t)id);
}
API void ra_unload(void) { rc_client_unload_game(client); }
API void ra_frame(void) { rc_client_do_frame(client); }
API void ra_idle(void) { rc_client_idle(client); }
API void ra_reset(void) { rc_client_reset(client); }
API size_t ra_presence(char* buffer, size_t size) { return rc_client_get_rich_presence_message(client, buffer, size); }

API size_t ra_save(uint8_t* data, size_t size) {
  size_t needed = rc_client_progress_size(client);
  if(data && size >= needed) rc_client_serialize_progress_sized(client, data, size);
  return needed;
}
API int ra_restore(const uint8_t* data, size_t size) { return rc_client_deserialize_progress_sized(client, data, size) == 0; }

API void ra_list(item_fn item) {
  rc_client_achievement_list_t* list = rc_client_create_achievement_list(client, RC_CLIENT_ACHIEVEMENT_CATEGORY_CORE, RC_CLIENT_ACHIEVEMENT_LIST_GROUPING_LOCK_STATE);
  if(!list) return;
  for(uint32_t b = 0; b < list->num_buckets; b++) {
    for(uint32_t i = 0; i < list->buckets[b].num_achievements; i++) {
      const rc_client_achievement_t* a = list->buckets[b].achievements[i];
      int unlocked = a->unlocked != RC_CLIENT_ACHIEVEMENT_UNLOCKED_NONE;
      item(a->id, a->title, a->description, unlocked ? a->badge_url : a->badge_locked_url, a->points, unlocked, (int64_t)a->unlock_time,
           a->measured_percent, a->measured_progress, a->rarity);
    }
  }
  rc_client_destroy_achievement_list(list);
}

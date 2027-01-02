// The thread that feeds the PlayStation 3's controllers. It takes the place of RPCS3's own, which reads them from
// windows and drivers; here they come from RichEMU.
#include "stdafx.h"
#include "engine.hpp"

#include "Emu/Memory/vm_ptr.h"
#include "Emu/Cell/ErrorCodes.h"
#include "Emu/Cell/Modules/cellPad.h"
#include "Emu/System.h"
#include "Emu/system_config.h"
#include "Input/pad_thread.h"
#include "Input/product_info.h"
#include "Input/wiimote_handler.h"
#include "Emu/Io/pad_config.h"
#include "Utilities/Thread.h"

extern void pad_state_notify_state_change(usz index, u32 state);
extern bool is_input_allowed();

std::string g_input_config_override;
cfg_input_configurations g_cfg_input_configs;

// Wii controllers as light guns are not for RichEMU.
wiimote_handler* wiimote_handler::get_instance() { return nullptr; }
std::vector<wiimote_state> wiimote_handler::get_states() { return {}; }

namespace pad {
atomic_t<pad_thread*> g_pad_thread = nullptr;
shared_mutex g_pad_mutex;
std::string g_title_id;
atomic_t<bool> g_started{false};
atomic_t<bool> g_reset{false};
atomic_t<bool> g_enabled{true};
atomic_t<bool> g_home_menu_requested{false};
}

namespace {

constexpr int Players = 4;
constexpr std::pair<u32, u32> buttons[] = {
  {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_UP}, {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_DOWN},
  {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_LEFT}, {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_RIGHT},
  {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_CROSS}, {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_CIRCLE},
  {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_SQUARE}, {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_TRIANGLE},
  {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_L1}, {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_R1},
  {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_L3}, {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_R3},
  {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_SELECT}, {CELL_PAD_BTN_OFFSET_DIGITAL1, CELL_PAD_CTRL_START},
  {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_L2}, {CELL_PAD_BTN_OFFSET_DIGITAL2, CELL_PAD_CTRL_R2}};

}

pad_thread::pad_thread(void* curthread, void* curwindow, std::string_view title_id) : m_curthread(curthread), m_curwindow(curwindow) {
  pad::g_title_id = title_id;
  pad::g_pad_thread = this;
  pad::g_started = false;
}

pad_thread::~pad_thread() { pad::g_pad_thread = nullptr; }

void pad_thread::Init() {
  std::lock_guard lock(pad::g_pad_mutex);
  const auto product = input::get_product_info(input::product_type::playstation_3_controller);
  m_info.now_connect = 0;
  num_ldd_pad = 0;
  for(u32 n = 0; n < CELL_PAD_MAX_PORT_NUM; n++) {
    auto pad = std::make_shared<Pad>(pad_handler::null, n, CELL_PAD_STATUS_DISCONNECTED, product.capabilites, CELL_PAD_DEV_TYPE_STANDARD);
    pad->Init(CELL_PAD_STATUS_DISCONNECTED, product.capabilites, CELL_PAD_DEV_TYPE_STANDARD, CELL_PAD_PCLASS_TYPE_STANDARD, product.pclass_profile,
      product.vendor_id, product.product_id, 100);
    for(auto [offset, code] : buttons) pad->m_buttons.emplace_back(offset, std::vector<std::set<u32>>{}, code);
    constexpr u32 sticks[] = {CELL_PAD_BTN_OFFSET_ANALOG_LEFT_X, CELL_PAD_BTN_OFFSET_ANALOG_LEFT_Y, CELL_PAD_BTN_OFFSET_ANALOG_RIGHT_X, CELL_PAD_BTN_OFFSET_ANALOG_RIGHT_Y};
    for(int s = 0; s < 4; s++) pad->m_sticks[s] = AnalogStick(sticks[s], {}, {});
    pad->m_sensors[0] = AnalogSensor(CELL_PAD_BTN_OFFSET_SENSOR_X, 0, 0, 0, DEFAULT_MOTION_X);
    pad->m_sensors[1] = AnalogSensor(CELL_PAD_BTN_OFFSET_SENSOR_Y, 0, 0, 0, DEFAULT_MOTION_Y);
    pad->m_sensors[2] = AnalogSensor(CELL_PAD_BTN_OFFSET_SENSOR_Z, 0, 0, 0, DEFAULT_MOTION_Z);
    pad->m_sensors[3] = AnalogSensor(CELL_PAD_BTN_OFFSET_SENSOR_G, 0, 0, 0, DEFAULT_MOTION_G);
    pad->m_vibrate_motors[0] = VibrateMotor(true);
    pad->m_vibrate_motors[1] = VibrateMotor(false);
    m_pads[n] = std::move(pad);
  }
}

void pad_thread::update_pad_states() {
  for(usz n = 0; n < m_pads.size(); n++) {
    const bool connected = m_pads[n]->is_connected();
    if(m_pads_connected[n] == connected) continue;
    pad_state_notify_state_change(n, connected ? CELL_PAD_STATUS_CONNECTED : CELL_PAD_STATUS_DISCONNECTED);
    m_pads_connected[n] = connected;
  }
}

void pad_thread::operator()() {
  Init();
  while(thread_ctrl::state() != thread_state::aborting) {
    {
      std::lock_guard lock(pad::g_pad_mutex);
      u32 count = 0;
      for(int player = 0; player < Players; player++) {
        auto& pad = *m_pads[player];
        if(pad.ldd) continue;
        const auto now = richemu::controller(player);
        if(now.connected != pad.is_connected())
          pad.m_port_status = (now.connected ? CELL_PAD_STATUS_CONNECTED : CELL_PAD_STATUS_DISCONNECTED) | CELL_PAD_STATUS_ASSIGN_CHANGES;
        if(!now.connected) continue;
        count++;
        for(usz n = 0; n < std::size(buttons); n++) {
          const u8 value = n < std::size(now.pressed) ? (now.pressed[n] ? 255 : 0) : n == std::size(now.pressed) ? now.left : now.right;
          pad.m_buttons[n].m_value = value;
          pad.m_buttons[n].m_pressed = value > 30;
        }
        for(int n = 0; n < 4; n++) pad.m_sticks[n].m_value = now.sticks[n];
        pad.m_buttons_external.resize(pad.m_buttons.size());
        for(usz n = 0; n < pad.m_buttons.size(); n++) {
          const auto& from = pad.m_buttons[n];
          pad.m_buttons_external[n] = {from.m_offset, from.m_outKeyCode, from.m_value, from.m_pressed};
        }
        for(int n = 0; n < 4; n++) pad.m_sticks_external[n] = {pad.m_sticks[n].m_offset, pad.m_sticks[n].m_value};
      }
      m_info.now_connect = count + num_ldd_pad;
      // After one of the console's own dialogs the game hears nothing until every button has been let go.
      if(m_info.ignore_input && !(m_info.system_info & CELL_PAD_INFO_INTERCEPTED)) {
        bool held = false;
        for(auto& pad : m_pads) for(auto& button : pad->m_buttons) held |= button.m_pressed;
        if(!held) m_info.ignore_input = false;
      }
    }
    if(Emu.IsRunning()) update_pad_states();
    pad::g_started = true;
    thread_ctrl::wait_for(Emu.IsPaused() ? 30'000 : 2'000);
  }
}

void pad_thread::SetRumble(u32 pad, u8 large_motor, u8 small_motor) {
  if(pad >= m_pads.size() || !m_pads[pad]) return;
  m_pads[pad]->m_vibrate_motors[0].value = large_motor;
  m_pads[pad]->m_vibrate_motors[1].value = small_motor;
  richemu::setRumble(static_cast<int>(pad), large_motor, small_motor ? 255 : 0);
}

void pad_thread::SetIntercepted(bool intercepted) {
  if(intercepted) m_info.system_info |= CELL_PAD_INFO_INTERCEPTED, m_info.ignore_input = true;
  else m_info.system_info &= ~CELL_PAD_INFO_INTERCEPTED;
}

// Controllers that a game makes up itself, for its own accessories.
void pad_thread::InitLddPad(u32 handle, const u32* port_status) {
  const auto product = input::get_product_info(input::product_type::playstation_3_controller);
  auto& pad = m_pads[handle];
  pad->ldd = true;
  pad->Init(port_status ? *port_status : CELL_PAD_STATUS_CONNECTED | CELL_PAD_STATUS_ASSIGN_CHANGES | CELL_PAD_STATUS_CUSTOM_CONTROLLER,
    CELL_PAD_CAPABILITY_PS3_CONFORMITY, CELL_PAD_DEV_TYPE_LDD, CELL_PAD_PCLASS_TYPE_STANDARD, product.pclass_profile, product.vendor_id, product.product_id, 50);
  num_ldd_pad++;
}

s32 pad_thread::AddLddPad() {
  for(u32 n = 0; n < CELL_PAD_MAX_PORT_NUM; n++) if(!m_pads[n]->ldd && !m_pads[n]->is_connected()) {
    InitLddPad(n, nullptr);
    return n;
  }
  return -1;
}

void pad_thread::UnregisterLddPad(u32 handle) {
  auto& pad = ::at32(m_pads, handle);
  pad->ldd = false;
  pad->m_port_status = CELL_PAD_STATUS_ASSIGN_CHANGES;
  num_ldd_pad--;
}

// RichEMU has menus of its own.
void pad_thread::open_home_menu() {}

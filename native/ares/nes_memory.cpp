#include <fc/fc.hpp>

// ares has no named memory area for NES cartridge RAM, so read it as the console would.
auto nesReadCartridge(uint16_t address) -> uint8_t {
  return ares::Famicom::cpu.readDebugger(address);
}

// Lets the library look into compressed disc images (CHD) of any system.
#include <cstdint>
#include <cstring>
#include <mutex>
#include <vector>

#include <libchdr/chd.h>

#if defined(_WIN32)
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

struct Disc {
  chd_file* file;
  uint32_t unit, hunkSize, hunk = ~0u;
  uint64_t size;
  std::vector<uint8_t> data;
};

EXPORT Disc* rich_chd_open(const char* path) {
  chd_file* file = nullptr;
  if(chd_open(path, CHD_OPEN_READ, nullptr, &file) != CHDERR_NONE) return nullptr;
  auto header = chd_get_header(file);
  auto disc = new Disc{file, header->unitbytes, header->hunkbytes};
  disc->size = header->logicalbytes;
  disc->data.resize(header->hunkbytes);
  return disc;
}

EXPORT void rich_chd_close(Disc* disc) {
  if(disc) chd_close(disc->file);
  delete disc;
}

EXPORT uint32_t rich_chd_unit(Disc* disc) { return disc->unit; }
EXPORT uint64_t rich_chd_size(Disc* disc) { return disc->size; }

// The description of one track, such as "TRACK:1 TYPE:MODE2_RAW SUBTYPE:NONE FRAMES:1234". Returns 0 after the last one.
EXPORT int rich_chd_track(Disc* disc, uint32_t index, char* text, uint32_t capacity) {
  for(uint32_t tag : {CDROM_TRACK_METADATA2_TAG, GDROM_TRACK_METADATA_TAG, CDROM_TRACK_METADATA_TAG}) {
    uint32_t length = 0;
    memset(text, 0, capacity);
    if(chd_get_metadata(disc->file, tag, index, text, capacity - 1, &length, nullptr, nullptr) == CHDERR_NONE) return 1;
  }
  return 0;
}

EXPORT int rich_chd_read(Disc* disc, uint64_t position, uint8_t* out, uint32_t size) {
  while(size) {
    if(position >= disc->size) return 0;
    const uint32_t hunk = (uint32_t)(position / disc->hunkSize), within = (uint32_t)(position % disc->hunkSize);
    if(hunk != disc->hunk) {
      disc->hunk = ~0u;
      if(chd_read(disc->file, hunk, disc->data.data()) != CHDERR_NONE) return 0;
      disc->hunk = hunk;
    }
    const uint32_t part = size < disc->hunkSize - within ? size : disc->hunkSize - within;
    memcpy(out, disc->data.data() + within, part);
    out += part, position += part, size -= part;
  }
  return 1;
}

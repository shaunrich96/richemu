/* Runs a game without the app: smoke <system> <rom> <resources> [frames] [button] */
#include "include/richemu_core.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

int main(int argc, char** argv) {
  if(argc < 4) return 2;
  int frames = argc > 4 ? atoi(argv[4]) : 120;
  rich_set_option("resources", argv[3]);
  if(getenv("RICH_DATA")) rich_set_option("data", getenv("RICH_DATA"));
  if(getenv("RICH_SYSTEM")) rich_set_option("system", getenv("RICH_SYSTEM"));
  if(getenv("RICH_TEST_BOOT")) rich_set_option("n64_boot_check", "false");
  if(getenv("RICH_N64_QUALITY")) rich_set_option("n64_quality", getenv("RICH_N64_QUALITY"));
  if(getenv("RICH_SNES_ACCURATE")) rich_set_option("snes_accurate", getenv("RICH_SNES_ACCURATE"));
  /* RICH_OPTIONS="name=value,name=value" */
  static char text[1000];
  if(getenv("RICH_OPTIONS")) snprintf(text, sizeof text, "%s", getenv("RICH_OPTIONS"));
  for(char* part = strtok(text, ","); part; part = strtok(NULL, ",")) {
    char* value = strchr(part, '=');
    if(value) *value = 0, rich_set_option(part, value + 1);
  }
  if(!rich_load(atoi(argv[1]), argv[2], NULL, 0)) { printf("load failed: %s\n", rich_last_error()); return 1; }
  if(argc > 5) rich_set_button(0, atoi(argv[5]), 1);
  if(getenv("RICH_POINTER")) { double x, y; if(sscanf(getenv("RICH_POINTER"), "%lf,%lf", &x, &y) == 2) rich_set_pointer(0, x, y, 1); }
  static int16_t audio[96000];
  int sound = 0, peak = 0;
  clock_t start = clock();
  for(int i = 0; i < frames; i++) {
    rich_run_frame();
    int count = rich_read_audio(audio, 48000);
    sound += count;
    for(int s = 0; s < count * 2; s++) if(abs(audio[s]) > peak) peak = abs(audio[s]);
    rich_video video;
    rich_get_video(&video);
    if(i % (frames / 6 + 1) == 0 || i == frames - 1) {
      uint32_t pixel = video.width ? video.pixels[video.height / 2 * video.width + video.width / 2] : 0;
      uint32_t upper = video.width ? video.pixels[video.height / 4 * video.width + video.width / 2] : 0;
      printf("frame %d: picture %llu %ux%u aspect %.2f upper %08x center %08x\n", i, (unsigned long long)video.frame, video.width, video.height, video.aspect, upper, pixel);
      fflush(stdout);
    }
  }
  double seconds = (double)(clock() - start) / CLOCKS_PER_SEC;
  uint8_t memory[16] = {0};
  uint32_t address = atoi(argv[1]) == 3 ? 0x1000 : 0x10;
  rich_read_memory(address, memory, 4);
  printf("%.0f fps, rate %.3f, sound %d peak %d, counter %u, state %zu, save %zu\n", frames / seconds, rich_frame_rate(),
         sound, peak, memory[0], rich_get_state(NULL, 0), rich_get_save(NULL, 0));
  rich_unload();
  return 0;
}

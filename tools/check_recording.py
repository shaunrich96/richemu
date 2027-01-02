"""Checks the video that the Windows workflow records. usage: check_recording.py <recordings folder> <screenshot while red> <player's report>"""
import pathlib, re, subprocess, sys
import imageio_ffmpeg
from PIL import Image

folder, shot, report = sys.argv[1:]
files = list(pathlib.Path(folder).iterdir())
assert len(files) == 1 and files[0].suffix == ".mp4", f"expected one video, found {files}"
ffmpeg = imageio_ffmpeg.get_ffmpeg_exe()

about = subprocess.run([ffmpeg, "-hide_banner", "-i", str(files[0]), "-af", "volumedetect", "-f", "null", "-"], capture_output=True, text=True).stderr
print(about)
told = float(re.search(r"recorded ([\d.]+) s", open(report).read())[1])
h, m, s = re.search(r"Duration: (\d+):(\d+):([\d.]+)", about).groups()
length = int(h) * 3600 + int(m) * 60 + float(s)
loudness = float(re.search(r"max_volume: (-?[\d.]+) dB", about)[1])

# The middle of each picture as one color, at a steady 60 per second.
raw = subprocess.run([ffmpeg, "-v", "error", "-i", str(files[0]), "-vf", "crop=64:64,fps=60,scale=1:1:in_color_matrix=bt709:in_range=tv", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], capture_output=True, check=True).stdout
colors = [tuple(raw[i:i + 3]) for i in range(0, len(raw), 3)]
picture = Image.open(shot).convert("RGB")
red = picture.getpixel((picture.width // 2, picture.height // 2))
near = [i for i, c in enumerate(colors) if max(abs(a - b) for a, b in zip(c, red)) <= 12]
held = len(near) / 60
pictures = len(re.findall(r"pts_time", subprocess.run([ffmpeg, "-hide_banner", "-i", str(files[0]), "-vf", "showinfo", "-an", "-f", "null", "-"], capture_output=True, text=True).stderr))
print(f"::notice title=Recording::{length:.2f} s long, the player said {told:.2f} s; {pictures} pictures; red {red} for {held:.2f} s from {near[0] / 60 if near else -1:.2f} s; loudest {loudness} dB; "
      + " | ".join(line.strip() for line in about.splitlines() if "Stream #0" in line)[:400])
assert "h264" in about and "aac" in about and re.search(r"Video: .*\b\d{4}x1080\b", about), "not the expected kind of video"
assert abs(length - told) < 0.2, "the video's length is wrong"
assert 3 < length < 5.5, "the pause is in the video, or something is missing"
assert red[0] > 120 and red[2] < 80, "the screenshot isn't red"
assert 0.7 < held < 1.3, "the red screen isn't in the video as long as it was held, or its color is wrong"
assert loudness > -40, "the video is silent"

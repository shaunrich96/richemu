"""Checks pictures of a plain, bright test game: check_filter.py off.png curved.png. Needs Pillow."""
import sys
from PIL import Image

off, curved = (Image.open(name).convert("L") for name in sys.argv[1:3])
width, height = off.size
center = lambda image: [image.getpixel((width // 2, y)) for y in range(height * 2 // 5, height * 3 // 5)]
plain, lines = center(off), center(curved)
# The picture is 4:3 in the middle of a wider window, so its corner is this far from the window's side.
side = (width - height * 4 // 3) // 2
corner = max(curved.getpixel((side + d, d)) for d in range(4))
average = lambda values: sum(values) / len(values)
print(f"{width}x{height}: without filter {min(plain)} to {max(plain)}, with it {min(lines)} to {max(lines)}, average {average(plain):.0f} and {average(lines):.0f}, corner {corner}")
assert max(plain) - min(plain) < 4, "the plain picture has stripes"
assert max(lines) - min(lines) > 40, "there are no scanlines"
# The test game is white, which can only get darker; see PictureFilterTests for the brightness of other colors.
assert average(lines) > 150, "the filter makes the picture too dark"
assert corner < 8, "the corner of the glass is not black"

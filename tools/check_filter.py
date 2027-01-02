"""Checks pictures of a test game that shows one plain color, which must not be white or the filter has no room to brighten it: check_filter.py off.png curved.png. Needs Pillow."""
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
assert max(lines) - min(lines) > 0.35 * average(plain), "there are no scanlines"
assert average(lines) > 0.9 * average(plain), "the filter makes the picture too dark"
assert corner < 8, "the corner of the glass is not black"

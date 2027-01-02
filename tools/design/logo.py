"""Makes every form of the app icon from the shapes below.

Usage: python3 tools/design/logo.py
Writes the drawings in design/icon, the Android vector drawables and the splash screen. The pictures in design/icon
(preview.png and store-512.png) are made from them with: node tools/design/logo-preview.js
"""
import os

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..')
RES = os.path.join(ROOT, 'src', 'VisaryNotes.App', 'Platforms', 'Android', 'Resources', 'drawable')

# A page with a folded corner. On it the V of Visary, one strip of paper folded at the foot with a white and a yellow
# side, and under it a stroke of the highlighter. All of it lies inside the 66 unit circle that no launcher cuts into,
# on Android's 108 unit canvas.
LEFT, TOP, RIGHT, BOTTOM = 33.5, 29, 74.5, 79
FOLD = 12
ROUND = 3.5
V_TOP, V_FOOT = 45.2, 66.8


def polygon(points):
    return 'M' + 'L'.join(f'{x:.2f},{y:.2f}' for x, y in points) + 'Z'


PAGE = (f'M{LEFT + ROUND},{TOP}H{RIGHT - FOLD}L{RIGHT},{TOP + FOLD}V{BOTTOM - ROUND}Q{RIGHT},{BOTTOM} {RIGHT - ROUND},{BOTTOM}'
        f'H{LEFT + ROUND}Q{LEFT},{BOTTOM} {LEFT},{BOTTOM - ROUND}V{TOP + ROUND}Q{LEFT},{TOP} {LEFT + ROUND},{TOP}Z')
CORNER = f'M{RIGHT - FOLD},{TOP}L{RIGHT},{TOP + FOLD}H{RIGHT - FOLD + 2.5}Q{RIGHT - FOLD},{TOP + FOLD} {RIGHT - FOLD},{TOP + FOLD - 2.5}Z'
BEHIND = [(39.4, V_TOP), (48.6, V_TOP), (58.6, V_FOOT), (49.8, V_FOOT)]
AHEAD = [(49.8, V_FOOT), (59.9, V_TOP + 0.9), (68.8, V_TOP - 1.5), (58.6, V_FOOT)]
STROKE = 'M42.2,70.3H65.8A2.1,2.1 0 0 1 65.8,74.5H42.2A2.1,2.1 0 0 1 42.2,70.3Z'


def behind_alone(gap=1.7):
    """The left arm with a gap at the fold, for one colour: what lies left of the edge of the right arm."""
    (x1, y1), (x2, y2) = AHEAD[0], AHEAD[1]
    edge = lambda y: x1 + (x2 - x1) * (y1 - y) / (y1 - y2) - gap
    (ax, ay), (bx, by) = BEHIND[1], BEHIND[2]
    lean = (bx - ax) / (by - ay)
    y = next(ay + i / 100 for i in range(3000) if ax + lean * i / 100 >= edge(ay + i / 100))
    (cx, cy), (dx, dy) = BEHIND[0], BEHIND[3]
    other = (dx - cx) / (dy - cy)
    z = next(cy + i / 100 for i in range(3000) if cx + other * i / 100 >= edge(cy + i / 100) or cy + i / 100 >= V_FOOT)
    return polygon([BEHIND[0], BEHIND[1], (ax + lean * (y - ay), y), (cx + other * (z - cy), z)])


# In one colour the page is solid, and the V and the stroke are cut out of it.
ALONE = PAGE + behind_alone() + polygon(AHEAD) + STROKE

# Light falls from above, on all of it alike.
GROUND = ('#FFDD33', '#FFC60A')
SHEET = ('#0E5340', '#07382B')
TURNED = ('#FFF0A0', '#FFDD55')
YELLOW = '#FFD21F'
WHITE = '#FFFEF8'
SHADOW = '#6B4A00'  # a soft contact shadow, as layers, because Android's drawables cannot blur
LAYERS = [(0.6, 0.12), (1.3, 0.08), (2.1, 0.05)]


def write(folder, name, text):
    with open(os.path.join(folder, name), 'w') as f:
        f.write(text)


def svg(body, box='0 0 108 108', size=432):
    return f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="{box}">\n{body}</svg>\n'


def drawable(note, body, attributes=''):
    return f'''<?xml version="1.0" encoding="utf-8"?>
<!-- {note} Made by tools/design/logo.py. Do not edit. -->
<vector xmlns:android="http://schemas.android.com/apk/res/android"{attributes}
    android:width="108dp"
    android:height="108dp"
    android:viewportWidth="108"
    android:viewportHeight="108">
{body}</vector>
'''


def gradient(name, colours, y1=TOP, y2=BOTTOM):
    return (f'    <linearGradient id="{name}" gradientUnits="userSpaceOnUse" x1="0" y1="{y1}" x2="0" y2="{y2}">'
            f'<stop offset="0" stop-color="{colours[0]}"/><stop offset="1" stop-color="{colours[1]}"/></linearGradient>\n')


def shaded(path, colours, y1=TOP, y2=BOTTOM):
    return f'''    <path android:pathData="{path}">
        <aapt:attr name="android:fillColor">
            <gradient android:type="linear" android:startX="54" android:startY="{y1}" android:endX="54" android:endY="{y2}"
                android:startColor="{colours[0]}" android:endColor="{colours[1]}" />
        </aapt:attr>
    </path>
'''


defs = '  <defs>\n' + gradient('ground', GROUND, 18, 90) + gradient('sheet', SHEET) + gradient('turned', TURNED, TOP, TOP + FOLD) + '  </defs>\n'
mark = (''.join(f'  <path transform="translate(0 {y})" fill="{SHADOW}" fill-opacity="{a}" d="{PAGE}"/>\n' for y, a in LAYERS)
        + f'  <path fill="url(#sheet)" d="{PAGE}"/>\n  <path fill="url(#turned)" d="{CORNER}"/>\n  <path fill="{WHITE}" d="{polygon(BEHIND)}"/>\n'
        + f'  <path fill="{YELLOW}" d="{polygon(AHEAD)}"/>\n  <path fill="{YELLOW}" d="{STROKE}"/>\n')
alone = f'  <path fill-rule="evenodd" d="{ALONE}"/>\n'
icons = os.path.join(ROOT, 'design', 'icon')
write(icons, 'visary-icon.svg', svg(defs + '  <rect width="108" height="108" fill="url(#ground)"/>\n' + mark))
write(icons, 'visary-icon-monochrome.svg', svg(alone))
write(os.path.join(ROOT, 'src', 'VisaryNotes.App', 'Resources', 'Splash'), 'splash.svg',
      svg(defs + '  <circle cx="54" cy="54" r="36" fill="url(#ground)"/>\n' + mark, '17 17 74 74', 128))


def flat(path, colour, more=''):
    return f'    <path android:fillColor="{colour}"{more} android:pathData="{path}" />\n'


AAPT = '\n    xmlns:aapt="http://schemas.android.com/aapt"'
write(RES, 'vn_icon_background.xml', drawable('The highlighter yellow behind the app icon.', shaded('M0,0h108v108h-108z', GROUND, 18, 90), AAPT))
write(RES, 'vn_icon_foreground.xml', drawable('The page of the app icon, with a folded V and a stroke of the highlighter.',
      ''.join(f'    <group android:translateY="{y}">\n    {flat(PAGE, SHADOW, f' android:fillAlpha="{a}"')}    </group>\n' for y, a in LAYERS)
      + shaded(PAGE, SHEET) + shaded(CORNER, TURNED, TOP, TOP + FOLD) + flat(polygon(BEHIND), WHITE) + flat(polygon(AHEAD), YELLOW) + flat(STROKE, YELLOW), AAPT))
write(RES, 'vn_icon_monochrome.xml', drawable('The same in one colour, which the launcher chooses, for themed icons on Android 13 and later.',
      flat(ALONE, '#FF000000', ' android:fillType="evenOdd"')))

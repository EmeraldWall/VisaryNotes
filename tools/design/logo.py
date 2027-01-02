"""Makes every form of the app icon from the shapes below.

Usage: python3 tools/design/logo.py
Writes the drawings in design/icon, the Android vector drawables and the splash screen. The pictures in design/icon
(preview.png and store-512.png) are made from them with: node tools/design/logo-preview.js
"""
import os

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..')
RES = os.path.join(ROOT, 'src', 'VisaryNotes.App', 'Platforms', 'Android', 'Resources', 'drawable')

# The V of Visary on Android's 108 unit canvas, inside the 66 unit circle that no launcher cuts into.
PAGE = 'M30.6,37.4H44.8L60.8,74.2H46.6Z'              # the left stroke, in the white of paper
STROKE = 'M46.6,74.2L62.4,38.1L77,33.9L60.8,74.2Z'  # the right stroke, by a highlighter with a slanted tip
CROSSING = 'M53.7,58L60.8,74.2H46.6Z'           # where the highlighter runs over the paper
PAGE_ALONE = 'M30.6,37.4H44.8L52.3,54.6L45.6,71.9Z'  # the left stroke with a gap, for one colour

PAPER, YELLOW, DEEP = '#FBFAF7', '#FFD84A', '#EDB91F'
TOP, BOTTOM = '#0C7A5A', '#064A39'

SHAPES = [(PAGE, PAPER), (STROKE, YELLOW), (CROSSING, DEEP)]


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


mark = ''.join(f'  <path fill="{colour}" d="{path}"/>\n' for path, colour in SHAPES)
ground = f'''  <defs>
    <linearGradient id="ground" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{TOP}"/><stop offset="1" stop-color="{BOTTOM}"/></linearGradient>
  </defs>
  <rect width="108" height="108" fill="url(#ground)"/>
'''
icons = os.path.join(ROOT, 'design', 'icon')
write(icons, 'visary-icon.svg', svg(ground + mark))
write(icons, 'visary-icon-monochrome.svg', svg(f'  <path d="{PAGE_ALONE} {STROKE}"/>\n'))
write(os.path.join(ROOT, 'src', 'VisaryNotes.App', 'Resources', 'Splash'), 'splash.svg',
      svg(f'  <circle cx="54" cy="54" r="36" fill="{TOP}"/>\n' + mark, '17 17 74 74', 128))

write(RES, 'vn_icon_background.xml', drawable('The green behind the app icon.', f'''    <path android:pathData="M0,0h108v108h-108z">
        <aapt:attr name="android:fillColor">
            <gradient android:type="linear" android:startX="54" android:startY="0" android:endX="54" android:endY="108"
                android:startColor="{TOP}" android:endColor="{BOTTOM}" />
        </aapt:attr>
    </path>
''', '\n    xmlns:aapt="http://schemas.android.com/aapt"'))
write(RES, 'vn_icon_foreground.xml', drawable('The V of the app icon: a stroke of paper and a stroke of highlighter.',
      ''.join(f'    <path android:fillColor="{colour}" android:pathData="{path}" />\n' for path, colour in SHAPES)))
write(RES, 'vn_icon_monochrome.xml', drawable('The V in one colour, which the launcher chooses, for themed icons on Android 13 and later.',
      f'    <path android:fillColor="#FF000000" android:pathData="{PAGE_ALONE} {STROKE}" />\n'))

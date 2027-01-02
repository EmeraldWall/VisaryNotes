"""Checks what ends up on paper and in signed PDFs, in Chromium at the size of a phone.

Usage: dotnet build -c Release tests/pages && python3 tests/pages/paper.py <work folder> <file>...
For a PDF it signs, writes, draws and moves marks by touch, saves, and compares the places on the screen with the saved
file as Poppler draws it. For any other file it prints to PDF and says how many sheets that takes.
"""
import json
import os
import subprocess
import sys

from PIL import Image
from playwright.sync_api import sync_playwright

HERE = os.path.dirname(os.path.abspath(__file__))
TOOL = os.path.join(HERE, 'bin', 'Release', 'net11.0', 'PageExport.dll')
FONTS = os.path.join(HERE, '..', '..', 'src', 'VisaryNotes.App', 'Resources', 'Fonts')
work = os.path.abspath(sys.argv[1])
os.makedirs(work, exist_ok=True)
failures = 0


def check(name, ok, detail=''):
    global failures
    failures += not ok
    print(('ok    ' if ok else 'FAIL  ') + name + ('' if ok else f'  {detail}'))


def app(*args):
    subprocess.run(['dotnet', TOOL, *args], check=True)


def box_of(image, test):
    found = [(x, y) for y in range(image.height) for x in range(image.width) if test(*image.getpixel((x, y))[:3])]
    if not found:
        return None
    xs, ys = zip(*found)
    return min(xs) / image.width, min(ys) / image.height, max(xs) / image.width, max(ys) / image.height


def sign(browser, path):
    name = os.path.basename(path)
    app(work, path)
    ctx = browser.new_context(viewport={'width': 360, 'height': 740}, device_scale_factor=2, is_mobile=True, has_touch=True)
    page = ctx.new_page()
    errors, sent = [], []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.expose_function('vnSinkPy', lambda b: sent.extend(json.loads(b)))
    page.add_init_script('window.vnSink = function(b){ window.vnSinkPy(b); };')
    page.goto('file://' + os.path.join(work, name + '.original.html'))
    page.wait_for_timeout(300)
    touch = ctx.new_cdp_session(page)

    def drag(points):
        x, y = points[0]
        touch.send('Input.dispatchTouchEvent', {'type': 'touchStart', 'touchPoints': [{'x': x, 'y': y}]})
        for x, y in points[1:]:
            touch.send('Input.dispatchTouchEvent', {'type': 'touchMove', 'touchPoints': [{'x': x, 'y': y}]})
        touch.send('Input.dispatchTouchEvent', {'type': 'touchEnd', 'touchPoints': []})
        page.wait_for_timeout(120)

    stamps = lambda: json.loads(page.evaluate('vnStamps()'))
    place = lambda css: page.evaluate('s => { const r = document.querySelector(s).getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; }', css)
    page.evaluate('vnMarking(true)')
    page.evaluate('vnStampAdd({t:"ink",a:1.2,w:0.1,k:0.006,c:"C0261C",l:[[0.06,0.55,0.36,0.92],[0.36,0.92,0.94,0.08]]})')
    x, y, w, h = place('.stamp.chosen')
    drag([(x + w / 2, y + h / 2), (x + w / 2 + 30, y + h / 2 - 40), (x + w / 2 + 60, y + h / 2 - 90)])
    x2, y2, _, _ = place('.stamp.chosen')
    check(f'{name}: a mark follows the finger', abs(x2 - x - 60) < 3 and (abs(y2 - y + 90) < 3 or stamps()[0]['y'] == 0), (x, y, x2, y2))
    x, y, w, h = place('.stamp .size')
    drag([(x + w / 2, y + h / 2), (x + w / 2 + 20, y + h / 2 + 10), (x + w / 2 + 40, y + h / 2 + 20)])
    check(f'{name}: the corner makes it larger', stamps()[0]['w'] > 0.12, stamps())
    page.evaluate('vnStampAdd({t:"text",v:"Asha Verma\\n2 January",s:0.04})')
    page.evaluate('vnDraw(true)')
    x, y, w, h = place('.pdf-page')
    scroll = page.evaluate('scrollY')
    drag([(x + 40, y + 60), (x + 90, y + 62), (x + 140, y + 60), (x + 190, y + 61)])
    check(f'{name}: drawing does not scroll the page', page.evaluate('scrollY') == scroll)
    check(f'{name}: three marks', [s['t'] for s in stamps()] == ['ink', 'text', 'ink'], stamps())
    line = stamps()[2]
    line['c'] = '00A000'
    words = dict(stamps()[1], c='D000D0')
    page.evaluate('s => vnSetStamps(s)', [dict(s, p=1) for s in (stamps()[0], words, line)])
    page.evaluate('vnDraw(false)')
    page.screenshot(path=os.path.join(work, name + '.sign.png'))
    json.dump(stamps(), open(os.path.join(work, 'marks.json'), 'w'))
    signed = os.path.join(work, name + '.signed.pdf')
    app('--stamps', path, os.path.join(work, 'marks.json'), signed)
    subprocess.run(['pdftoppm', '-r', '72', '-l', '1', '-png', '-singlefile', '-cropbox', signed, signed], check=True)
    # The page on the screen without its words, beside the page in the file.
    page.evaluate('document.querySelectorAll(".pdf-wait,.stamp button").forEach(e => e.remove()); vnChrome(0, 0, 360); scrollTo(0, 0)')
    page.locator('.pdf-page').first.screenshot(path=signed + '.screen.png')
    screen, file = (Image.open(f).convert('RGB') for f in (signed + '.screen.png', signed + '.png'))
    for what, test in (('tick', lambda r, g, b: r > 150 and g < 90 and b < 90), ('line', lambda r, g, b: g > 130 and r < 90 and b < 90), ('words', lambda r, g, b: b > 150 and r > 150 and g < 90)):
        a, b = box_of(screen, test), box_of(file, test)
        check(f'{name}: the {what} is in the same place in the file', a and b and all(abs(p - q) < 0.015 for p, q in zip(a, b)), (a, b))
    page.evaluate('vnSetStamps([{p:1,t:"ink",c:"111111",x:0.3,y:0.3,w:0.2,h:0.1,k:0.004,l:[[0.1,0.1,0.9,0.9]]}])')
    x, y, w, h = place('.stamp')
    page.touchscreen.tap(x + w / 2, y + h / 2)
    x, y, w, h = place('.stamp .off')
    page.touchscreen.tap(x + w / 2, y + h / 2)
    page.wait_for_timeout(120)
    check(f'{name}: a mark is taken off', stamps() == [])
    check(f'{name}: no tap reached the app', not any(m['k'] in ('tap', 'mark') for m in sent), sent[-5:])
    check(f'{name}: no script errors', not errors, errors[:2])
    ctx.close()


def paper(browser, path):
    name = os.path.basename(path)
    html = os.path.join(work, name + '.print.html')
    app('--print', html, path)
    page = browser.new_page()
    page.route('**/*.ttf', lambda r: r.fulfill(path=os.path.join(FONTS, os.path.basename(r.request.url))))
    page.goto('file://' + html)
    page.pdf(path=html + '.pdf', prefer_css_page_size=True)
    info = subprocess.run(['pdfinfo', html + '.pdf'], capture_output=True, text=True).stdout
    subprocess.run(['pdftoppm', '-r', '40', '-l', '3', '-png', html + '.pdf', html], check=True)
    print('print ' + name + ': ' + ', '.join(l.split(':')[1].strip() for l in info.splitlines() if l.startswith(('Pages', 'Page size'))))
    page.close()


with sync_playwright() as p:
    browser = p.chromium.launch(executable_path='/opt/pw-browsers/chromium' if os.path.exists('/opt/pw-browsers/chromium') else None)
    for path in sys.argv[2:]:
        (sign if path.endswith('.pdf') else paper)(browser, path)
    browser.close()
print(failures, 'failure(s)')
sys.exit(failures > 0)

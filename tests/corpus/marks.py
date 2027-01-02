"""Checks what the app writes into PDFs by drawing them with Poppler: marks must be where they were put, on pages that
are turned or cropped too, the rest of the page must not change, and pages taken into a new file must look the same.

Usage: dotnet build -c Release tests/pages && python3 tests/corpus/marks.py <empty folder> <file.pdf>...
Needs pikepdf, Pillow and pdftoppm.
"""
import os
import subprocess
import sys

import pikepdf
from PIL import Image, ImageChops

OUT = os.path.abspath(sys.argv[1])
os.makedirs(OUT, exist_ok=True)
TOOL = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'pages', 'bin', 'Release', 'net11.0', 'PageExport.dll')
problems = 0


def bad(*words):
    global problems
    problems += 1
    print('PROBLEM', *words)


def app(*args):
    done = subprocess.run(['dotnet', TOOL, *args], capture_output=True, text=True)
    if done.returncode:
        bad(args[1], [x for x in done.stderr.splitlines() if x.strip()][:3])
    return done.returncode == 0


def draw(path, pages=4):
    subprocess.run(['pdftoppm', '-r', '50', '-l', str(pages), '-cropbox', '-png', path, path + '-p'], check=True, capture_output=True)
    folder = os.path.dirname(path)
    names = sorted(f for f in os.listdir(folder) if f.startswith(os.path.basename(path) + '-p') and f.endswith('.png'))
    return [Image.open(os.path.join(folder, f)).convert('RGB') for f in names]


def colour(image, test):
    """The box of the pixels of a colour, in fractions of the page."""
    found = [(x, y) for y in range(image.height) for x in range(image.width) if test(*image.getpixel((x, y)))]
    if not found:
        return None
    xs, ys = zip(*found)
    return min(xs) / image.width, min(ys) / image.height, (max(xs) + 1) / image.width, (max(ys) + 1) / image.height


def close(a, b, by=0.025):
    return a and all(abs(x - y) <= by for x, y in zip(a, b))


def variants(path):
    """The file itself, and copies with turned and cropped pages and with the older and newer list of objects."""
    name = os.path.splitext(os.path.basename(path))[0]
    yield path
    for turn in (90, 180, 270):
        with pikepdf.open(path) as pdf:
            for page in pdf.pages:
                l, b, r, t = [float(v) for v in page.mediabox]
                page.cropbox = [l + 30, b + 50, r - 10, t - 20]
                page.rotate(turn, relative=False)
            made = os.path.join(OUT, f'{name}-{turn}.pdf')
            pdf.save(made, object_stream_mode=pikepdf.ObjectStreamMode.generate if turn == 90 else pikepdf.ObjectStreamMode.disable)
        yield made


for source in sys.argv[2:]:
    for path in variants(source):
        name = os.path.splitext(os.path.basename(path))[0]
        before = draw(path) if path.startswith(OUT) else None
        if before is None:
            copy = os.path.join(OUT, name + '-plain.pdf')
            with open(path, 'rb') as a, open(copy, 'wb') as b:
                b.write(a.read())
            before = draw(copy)
        marked = os.path.join(OUT, name + '-marked.pdf')
        if app('--marks', path, marked):
            with pikepdf.open(marked) as pdf:
                for issue in pdf.check_pdf_syntax():
                    print('note', name, issue)
            original = open(path, 'rb').read()
            if not open(marked, 'rb').read().startswith(original):
                print('note', name, 'was written again from the start')
            text = subprocess.run(['pdftotext', '-l', '1', marked, '-'], capture_output=True, text=True).stdout
            if 'Seen \u20ac' not in text:
                bad(name, 'the words cannot be found in the file')
            for n, (a, b) in enumerate(zip(before, draw(marked))):
                red = colour(b, lambda r, g, bl: r > 200 and g < 90 and bl < 90)
                green = colour(b, lambda r, g, bl: g > 150 and r < 90 and bl < 90)
                if not close(red, (0.1, 0.1, 0.2, 0.2)) or not close(green, (0.7, 0.1, 0.84, 0.2)):
                    bad(name, 'page', n + 1, 'marks are at', red, green)
                blue = colour(b, lambda r, g, bl: bl > 200 and r < 110 and g < 110)
                if not blue or abs(blue[0] - 0.5) > 0.03 or not 0.5 <= blue[1] <= 0.53:
                    bad(name, 'page', n + 1, 'words are at', blue)
                # Below the marks nothing may change.
                strip = (0, int(a.height * 0.72), a.width, a.height)
                if ImageChops.difference(a.crop(strip), b.crop(strip)).getbbox():
                    bad(name, 'page', n + 1, 'the rest of the page changed')

        with pikepdf.open(path) as pdf:
            count = min(4, len(pdf.pages))
        made = os.path.join(OUT, name + '-made.pdf')
        if app('--pages', made, *[f'0:{n}:0' for n in range(count, 0, -1)], '0:1:90', '--', path):
            after = draw(made, count + 1)
            for a, b in zip(before[:count], reversed(after[:count])):
                if a.size != b.size or max(v for _, v in ImageChops.difference(a, b).getextrema()) > 60:
                    bad(name, 'a page looks different in the new file', a.size, b.size)
            if ImageChops.difference(after[-1], before[0].rotate(-90, expand=True)).getbbox() and max(v for _, v in ImageChops.difference(after[-1], before[0].rotate(-90, expand=True).resize(after[-1].size)).getextrema()) > 200 and after[-1].size != (before[0].height, before[0].width):
                bad(name, 'the turned page is wrong')
print('done,', problems, 'problems')
sys.exit(problems > 0)

"""Opens the reader's pages in Chromium at the size of a phone and checks what the reader's script does.

Usage: python3 tests/pages/check.py <work folder> [files]
With marks.xlsx, stock-12000-rows.xlsx and lecture.pptx from tests/corpus/make.py it checks workbooks and slides, and with
any PDF of six pages or more it checks PDFs.
Needs Playwright for Python with a Chromium, and the dotnet SDK. The script plays the app's part: it answers the
page's messages with the words, reflowed text and images the app would send.
"""
import json
import os
import subprocess
import sys

from playwright.sync_api import sync_playwright

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURES = os.path.join(HERE, '..', 'VisaryNotes.Core.Tests', 'Fixtures')
FONTS = os.path.join(HERE, '..', '..', 'src', 'VisaryNotes.App', 'Resources', 'Fonts')
work = sys.argv[1]
extra = sys.argv[2:]
failures = []


def check(name, ok, detail=''):
    print(('ok    ' if ok else 'FAIL  ') + name + ('' if ok else f'  {detail}'))
    if not ok:
        failures.append(name)


# WebViews before 128 give places inside a zoomed page in its own pixels.
OLD_ZOOM = """for (const kind of [Element, Range]) {
  const now = kind.prototype.getBoundingClientRect, all = kind.prototype.getClientRects;
  const old = (x, b) => { const e = x.startContainer || x, d = (e.nodeType === 1 ? e : e.parentNode).closest('.desk'), z = d && d !== e && parseFloat(d.style.zoom) || 1;
    return new DOMRect(b.left / z, b.top / z, b.width / z, b.height / z); };
  kind.prototype.trueBox = now;
  kind.prototype.getBoundingClientRect = function () { return old(this, now.call(this)); };
  kind.prototype.getClientRects = function () { return Array.from(all.call(this)).map(b => old(this, b)); };
}"""


class Phone:
    """One open document. Messages from the page land in self.sent."""

    def __init__(self, browser, path, highlights=None, old=False, old_zoom=False):
        self.name = os.path.basename(path)
        self.sent = []
        self.ctx = browser.new_context(viewport={'width': 360, 'height': 740}, device_scale_factor=2, is_mobile=True, has_touch=True)
        self.page = self.ctx.new_page()
        self.errors = []
        self.page.on('pageerror', lambda e: self.errors.append(str(e)))
        self.page.expose_function('vnSinkPy', self.receive)
        self.page.add_init_script('window.vnSink = function(b){ window.vnSinkPy(b); };'
                                  + ('Object.defineProperty(CSS, "highlights", {value: undefined});' if old else '') + (OLD_ZOOM if old_zoom else ''))
        pages = path.rsplit('.', 2)[0] + '.parts.json'
        self.pages = json.load(open(pages)) if os.path.exists(pages) else None
        self.flow = path.endswith('.reading.html')
        self.asked = []
        self.page.route('**/*.ttf', lambda r: r.fulfill(path=os.path.join(FONTS, os.path.basename(r.request.url))))
        self.page.goto('file://' + path)
        self.wait(300)
        if highlights:
            self.page.evaluate('m => window.vnSetHighlights(m)', highlights)

    def receive(self, batch):
        for m in json.loads(batch):
            self.sent.append(m)
            if m['k'] == 'pages':
                self.asked.append((m['from'], m['to']))
            elif m['k'] == 'rows':
                self.asked.append((m['s'], m['from'], m['to']))

    def answer(self):
        """Sends every page the document asked for and was not sent yet."""
        asked, self.asked = self.asked, []
        for request in asked:
            if len(request) == 3:
                sheet, a, b = request
                rows = self.pages[sheet - 1]['cards' if self.flow else 'grid'][a:b]
                self.page.evaluate('([n, a, b, h]) => window.vnRows(n, a, b, h)', [sheet, a, b, ''.join(rows)])
                continue
            a, b = request
            for n in range(a, b + 1):
                p = self.pages[n - 1]
                if self.flow or 'drawn' in p:
                    self.page.evaluate('([n, h]) => window.vnPageFlow(n, h)', [n, p['html'] if self.flow else p['drawn']])
                else:
                    self.page.evaluate('([n, s]) => window.vnPageImage(n, s)', [n, 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7'])
                    self.page.evaluate('([n, w]) => window.vnPageText(n, w)', [n, p['words']])

    def wait(self, ms=200):
        self.page.wait_for_timeout(ms)

    def settle(self):
        for _ in range(6):
            self.wait(150)
            if not self.asked:
                break
            self.answer()
        self.wait(150)

    def js(self, code, arg=None):
        return self.page.evaluate(code, arg)

    def select(self, text, nth=0):
        """Selects a run of text inside the page, as a long press and drag does."""
        return self.js('''([text, nth]) => {
            const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT); let n, seen = 0;
            while ((n = w.nextNode())) {
              if (n.parentNode.closest('script,style,.no-index')) continue;
              for (let i = n.nodeValue.indexOf(text); i >= 0; i = n.nodeValue.indexOf(text, i + 1)) {
                if (seen++ !== nth) continue;
                const r = document.createRange(); r.setStart(n, i); r.setEnd(n, i + text.length);
                const s = getSelection(); s.removeAllRanges(); s.addRange(r); return true;
              } }
            return false; }''', [text, nth])

    def painted(self, name='vn-hl'):
        return self.js('n => CSS.highlights && CSS.highlights.has(n) ? Array.from(CSS.highlights.get(n)).map(r => r.toString()) : []', name)

    def close(self):
        check(f'{self.name}: no script errors', not self.errors, self.errors[:2])
        self.ctx.close()


REPEATED = """# Office notice

Send **the form** to the office. The team checks the form and signs the form.

A second paragraph says the form is late, with a long line so that the screen has to break it more than once.

> The form again, in a quote.

| Name | Status |
| --- | --- |
| the form | open |
"""


def export(files):
    out = os.path.join(work, 'pages')
    subprocess.run(['dotnet', 'run', '-c', 'Release', '--project', HERE, '--', out] + files, check=True)
    return out


def documents(browser, out):
    p = Phone(browser, os.path.join(out, 'sample.docx.reading.html'))
    check('ready message arrives', any(m['k'] == 'ready' for m in p.sent), p.sent)
    check('nothing wider than the screen', p.js('document.documentElement.scrollWidth') <= 360, p.js('document.documentElement.scrollWidth'))
    p.close()

    # The words come back several times: the anchor must bring back the one that was picked.
    p = Phone(browser, os.path.join(out, 'repeated.md.reading.html'))
    for nth in range(5):
        p.select('the form' if nth < 4 else 'form', nth if nth < 4 else 5)
        want = p.js('(() => { const r = getSelection().getRangeAt(0).getBoundingClientRect(); return [r.left, r.top + scrollY]; })()')
        got = json.loads(p.js('window.vnTakeSelection()'))
        p.js('m => window.vnSetHighlights([m])', {'i': 7, 't': got['text'], 'b': got['before'], 'a': got['after'], 'p': 0})
        at = p.js('(() => { const r = Array.from(CSS.highlights.get("vn-hl"))[0].getBoundingClientRect(); return [r.left, r.top + scrollY]; })()')
        check(f'repeated words, choice {nth + 1}: the picked one is marked', abs(at[0] - want[0]) < 2 and abs(at[1] - want[1]) < 2, (at, want))
    # A tap on the mark reports it, a tap elsewhere toggles the bars.
    box = p.js('(() => { const b = Array.from(CSS.highlights.get("vn-hl"))[0]; b.startContainer.parentNode.scrollIntoView({block:"center"}); const r = b.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; })()')
    p.sent.clear()
    p.page.touchscreen.tap(*box)
    p.wait()
    check('tapping a highlight reports it', any(m['k'] == 'mark' and m['i'] == 7 for m in p.sent), p.sent)
    p.close()

    # A passage across paragraphs.
    p = Phone(browser, os.path.join(out, 'sample.docx.reading.html'))
    text = p.js('''() => { const ps = document.querySelectorAll('main p'); const r = document.createRange();
        r.setStart(ps[0].firstChild.firstChild || ps[0].firstChild, 0); r.setEndAfter(ps[1].lastChild); const s = getSelection(); s.removeAllRanges(); s.addRange(r); return s.toString(); }''')
    got = json.loads(p.js('window.vnTakeSelection()'))
    p.js('m => window.vnSetHighlights([m])', {'i': 1, 't': got['text'], 'b': got['before'], 'a': got['after'], 'p': 0})
    painted = p.painted()
    check('a passage across paragraphs is marked whole', painted and ''.join(painted[0].split()) == ''.join(text.split()), (painted, text))
    p.close()

    p = Phone(browser, os.path.join(out, 'sample.docx.reading.html'), [{'i': 1, 't': 'paragraph', 'b': '', 'a': '', 'p': 0}], old=True)
    check('an old WebView still shows highlights', p.js('document.querySelectorAll("#vn-hl div").length') > 0)
    p.close()


def text_size(browser, out, name):
    """From the smallest to the largest text and back, with the line that is being read kept in its place."""
    p = Phone(browser, os.path.join(out, name))
    p.settle()
    p.js('window.vnScrollTo(0.4)')
    p.settle()
    at = '() => { const e = document.elementFromPoint(180, 62).closest("p,li,h1,h2,h3,tr"); window.held = window.held || e; return window.held.getBoundingClientRect(); }'
    p.js(at)
    for px in (28, 14, 22, 17):
        p.js('s => window.vnTextSize(s)', px)
        p.settle()
        b = p.js(at)
        size = p.js('getComputedStyle(document.querySelector(".reading")).fontSize')
        check(f'text of {px} px keeps the line being read in {name}', size == f'{px}px' and b['top'] < 110 and b['bottom'] > 40, (size, b))
    check('and is not wider than the screen', p.js('document.documentElement.scrollWidth') <= 360)
    p.close()


def pdf(browser, out, name):
    p = Phone(browser, os.path.join(out, name + '.original.html'))
    count = len(p.pages)
    p.settle()
    first = p.sent and [m for m in p.sent if m['k'] == 'pages'][0]
    check('only the first pages are asked for', first and first['from'] == 1 and first['to'] <= 4, first)
    p.js('n => window.vnGoPage(n)', count // 2)
    p.settle()
    p.js('n => window.vnGoPage(n)', count)
    p.settle()
    drawn = p.js('document.querySelectorAll("img[src]").length')
    check('far pages are let go', drawn <= 14, drawn)
    # Words lie where they are printed: compare one box with the file's own numbers.
    p.js('window.vnGoPage(3)')
    p.settle()
    word = p.pages[2]['words'][5]
    off = p.js('''([w]) => { const pg = document.querySelector('[data-page="3"]').getBoundingClientRect(), s = document.querySelectorAll('[data-page="3"] .pdf-text span')[5];
        const r = document.createRange(); r.setStart(s.firstChild, 0); r.setEnd(s.firstChild, w[0].length); const b = r.getBoundingClientRect();
        return [Math.abs(b.left - pg.left - w[1] * pg.width), Math.abs(b.width - w[3] * pg.width)]; }''', [word])
    check('selectable words lie on the printed ones', off[0] < 1.5 and off[1] < 2, off)
    text = ' '.join(w[0] for w in p.pages[2]['words'][40:52])
    ok = p.js('''() => { const s = document.querySelectorAll('[data-page="3"] .pdf-text span'), r = document.createRange(); r.setStart(s[40].firstChild, 0); r.setEnd(s[51].firstChild, s[51].firstChild.length - 1);
        const x = getSelection(); x.removeAllRanges(); x.addRange(r); return true; }''')
    got = json.loads(p.js('window.vnTakeSelection()'))
    check('a selection on a PDF page knows its page and words', ok and got['page'] == 3 and got['text'].split() == text.split(), (got, text))
    mark = {'i': 5, 't': got['text'], 'b': got['before'], 'a': got['after'], 'p': 3}
    p.close()

    # The same mark is found again after opening at another page, and in the other view.
    for view in ('original', 'reading'):
        p = Phone(browser, os.path.join(out, f'{name}.{view}.html'), [mark])
        p.settle()
        p.js('window.vnGoMark(5)')
        p.settle()
        p.wait(300)
        hit = p.js('''() => { const h = CSS.highlights.get('vn-hl'); if (!h) return null; const r = Array.from(h)[0]; const b = r.getBoundingClientRect();
            return [r.toString(), b.top, r.startContainer.parentNode.closest('[data-page]').getAttribute('data-page')]; }''')
        check(f'a source link lands on the passage ({view})', hit and hit[2] == '3' and 40 < hit[1] < 500 and ''.join(hit[0].split()) == ''.join(text.split()), hit)
        p.close()

    p = Phone(browser, os.path.join(out, name + '.reading.html'))
    p.settle()
    p.js('window.vnScrollTo(0.5)')
    p.settle()
    p.sent.clear()
    p.js('window.scrollBy(0, 5)')
    p.settle()
    p.wait(700)
    at = [m for m in p.sent if m['k'] == 'progress']
    check('position is counted in pages', at and abs(at[-1]['f'] - 0.5) < 0.02, at)
    n = p.js('([q, pg]) => window.vnFind(q, pg, 1)', ['the', at[-1]['page'] if at else 1])
    p.wait()
    check('find paints the matches and the current one', n > 1 and len(p.painted('vn-find-now')) == 1, (n, p.painted('vn-find-now')))
    p.close()


def workbook(browser, out):
    p = Phone(browser, os.path.join(out, 'marks.xlsx.original.html'))
    p.settle()
    check('rows arrive for the first sheet', p.js('document.querySelectorAll(".rows [data-row]").length') == 48)
    p.js('window.scrollTo(400, 1500)')
    p.wait()
    head = p.js('(() => { const r = document.querySelector(".pin thead th").getBoundingClientRect(); return [r.left, r.top]; })()') if p.js('!!document.querySelector(".pin")') else None
    check('headings and first column stay in sight', head and abs(head[0]) < 1 and 48 <= head[1] < 140, head)
    p.sent.clear()
    p.page.touchscreen.tap(150, 400)
    p.wait()
    check('tapping a row reports it', any(m['k'] == 'row' and m['s'] == 1 and m['r'] > 10 for m in p.sent), p.sent)
    p.js('document.querySelector("[data-tab=\\"2\\"]").click()')
    p.settle()
    check('another sheet opens', 'Wednesday' in p.js('document.querySelector(".sheet:not([hidden])").innerText'))
    p.js('document.querySelector("[data-tab=\\"1\\"]").click()')
    p.wait()
    check('a sheet keeps its place', p.js('[scrollX, scrollY]') == [400, 1500] or p.js('scrollY') > 1000, p.js('[scrollX, scrollY]'))
    p.close()

    p = Phone(browser, os.path.join(out, 'stock-12000-rows.xlsx.original.html'))
    p.settle()
    check('a large sheet starts with few rows', p.js('document.querySelectorAll("tr").length') < 400, p.js('document.querySelectorAll("tr").length'))
    p.js('window.vnFind("ITM-11000", 1, 11001)')
    p.settle()
    p.wait(300)
    now = p.painted('vn-find-now')
    top = p.js('document.querySelector("[data-row=\\"11001\\"]")?.getBoundingClientRect().top')
    check('find goes to a row far down', now == ['ITM-11000'] and top and 50 < top < 600, (now, top))
    check('without loading all rows before it', p.js('document.querySelectorAll("tr").length') < 800, p.js('document.querySelectorAll("tr").length'))
    p.js('window.scrollBy(0, -3000)')
    p.settle()
    check('rows above come back while scrolling up', p.js('document.querySelector(".rows [data-row]").getAttribute("data-row") * 1') < 10980)
    p.js('window.vnScrollTo(0.5)')
    p.settle()
    p.sent.clear()
    p.js('window.scrollBy(0, 3)')
    p.wait(700)
    at = [m['f'] for m in p.sent if m['k'] == 'progress']
    check('the place in a sheet is kept', at and abs(at[-1] - 0.5) < 0.01, at)
    p.close()

    p = Phone(browser, os.path.join(out, 'marks.xlsx.reading.html'))
    p.settle()
    check('cards fit the screen', p.js('document.documentElement.scrollWidth') <= 360, p.js('document.documentElement.scrollWidth'))
    p.close()


def slides(browser, out):
    p = Phone(browser, os.path.join(out, 'lecture.pptx.original.html'))
    p.settle()
    check('slides fit the screen', p.js('document.documentElement.scrollWidth') <= 360, p.js('document.documentElement.scrollWidth'))
    p.js('window.vnFind("Stroma", 4, 0)')
    p.settle()
    p.wait(300)
    check('find works on slides', p.painted('vn-find-now') == ['Stroma'], p.painted('vn-find-now'))
    p.close()

    for old in (False, True):
        p = Phone(browser, os.path.join(out, 'lecture.pptx.original.html'), old_zoom=old)
        kind = 'an old WebView' if old else 'a new WebView'
        box = 'trueBox' if old else 'getBoundingClientRect'
        for place in (0, 0.5, 0.99):
            p.js('f => window.vnScrollTo(f)', place)
            p.settle()
            empty = p.js('box => Array.from(document.querySelectorAll("[data-page]")).filter(e => { const b = e[box](); return b.bottom > 0 && b.top < innerHeight && !e.hasAttribute("data-ready"); }).length', box)
            at = p.js('box => document.querySelector(\'[data-page="5"]\')[box]().top', box)
            check(f'every slide in sight is drawn in {kind} at {place}', empty == 0, empty)
            check(f'and the place is right at {place}', place != 0.5 or 0 <= at < 90, at)
        # Tapping a text, and beside one, means that text.
        p.js('() => { window.scrollTo(0, 0); window.vnEditing(true); }')
        p.settle()
        for text, dx, dy in (('What the leaf needs', 0, 0), ('Through the stomata', 0, 24)):
            want = p.js('t => Array.from(document.querySelectorAll("[data-p]")).find(e => e.textContent.includes(t)).getAttribute("data-p") * 1', text)
            b = p.js('([t, box]) => { const b = Array.from(document.querySelectorAll("[data-p]")).find(e => e.textContent.includes(t))[box](); return [b.left + b.width / 2, b.top + b.height / 2]; }', [text, box])
            p.sent.clear()
            p.page.touchscreen.tap(b[0] + dx, b[1] + dy)
            p.wait()
            check(f'tapping {"beside " if dy else ""}a text on a slide changes it in {kind}', [m['p'] for m in p.sent if m['k'] == 'edit'] == [want], (want, p.sent))
        p.close()


with sync_playwright() as pw:
    exe = '/opt/pw-browsers/chromium'
    browser = pw.chromium.launch(**({'executable_path': exe} if os.path.isfile(exe) else {}))
    os.makedirs(work, exist_ok=True)
    repeated = os.path.join(work, 'repeated.md')
    with open(repeated, 'w') as f:
        f.write(REPEATED)
    files = [os.path.join(FIXTURES, 'sample.docx'), repeated] + extra
    from_corpus = [f for f in extra if os.path.basename(f) in ('marks.xlsx', 'stock-12000-rows.xlsx', 'lecture.pptx')]
    out = export(files)
    documents(browser, out)
    if len(from_corpus) == 3:
        workbook(browser, out)
        slides(browser, out)
    for f in extra:
        if f.endswith('.pdf'):
            pdf(browser, out, os.path.basename(f))
            text_size(browser, out, os.path.basename(f) + '.reading.html')
    browser.close()

print(f'{len(failures)} failure(s)')
sys.exit(1 if failures else 0)

"""Makes a set of documents like those students and office workers are sent, to test the readers on.

Usage: python3 tests/corpus/make.py <output folder>
Needs python-docx, python-pptx, openpyxl, xlwt, Pillow, pikepdf and LibreOffice (soffice). Everything in the files is invented.

Each base file is also saved by LibreOffice in the other formats, because every program writes them differently. The
folder gets expect.json: for each file the words that must be found in it, or "error" when it must be refused.
"""
import io
import json
import os
import random
import shutil
import subprocess
import sys
from datetime import date, datetime, time

import docx
import xlwt
from docx.shared import Pt as DPt
from openpyxl import Workbook
from openpyxl.styles import Alignment, Font, PatternFill
from PIL import Image, ImageDraw
from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.dml.color import RGBColor
from pptx.enum.chart import XL_CHART_TYPE
from pptx.enum.shapes import MSO_SHAPE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.util import Emu, Inches, Pt

OUT = sys.argv[1]
shutil.rmtree(OUT, ignore_errors=True)
os.makedirs(OUT)
expect = {}
random.seed(26)
NAMES = 'Asha Verma,Rohit Nair,Meera Iyer,Kabir Khan,Sana Shaikh,Dev Patel,Nisha Rao,Arjun Das,Leela Menon,Farhan Ali,Pooja Joshi,Vikram Singh'.split(',')
LAKH = r'[>=10000000]##\,##\,##\,##0;[>=100000]##\,##\,##0;##,##0'


def path(name):
    return os.path.join(OUT, name)


def says(name, *words):
    expect[name] = list(words)


def convert(name, *formats):
    """Saves a file again with LibreOffice, as name-lo.ext."""
    for f in formats:
        target = f.split(':')[0]
        tmp = path('tmp')
        subprocess.run(['soffice', '--headless', '--convert-to', f, '--outdir', tmp, path(name)], check=True, capture_output=True)
        made = f'{os.path.splitext(name)[0]}-lo.{target}'
        shutil.move(os.path.join(tmp, os.path.splitext(name)[0] + '.' + target), path(made))
        expect[made] = expect[name]


def photo(w, h, text):
    im = Image.new('RGB', (w, h), (70, 110, 150))
    d = ImageDraw.Draw(im)
    d.rectangle([w * .1, h * .1, w * .9, h * .9], fill=(235, 200, 90))
    d.text((w * .2, h * .45), text, fill=(20, 20, 20), font_size=h // 8)
    b = io.BytesIO()
    im.save(b, 'PNG')
    b.seek(0)
    return b


# Workbooks

def marks():
    wb = Workbook()
    ws = wb.active
    ws.title = 'Term 1'
    ws.merge_cells('A1:H1')
    ws['A1'] = 'Class 10 B: marks for term 1'
    ws['A1'].font = Font(bold=True, size=14)
    ws.append([])
    ws.append(['Roll no', 'Name', 'Maths', 'Physics', 'Chemistry', 'Total', 'Percent', 'Result'])
    for c in ws[3]:
        c.font = Font(bold=True)
        c.fill = PatternFill('solid', fgColor='FFD9E1F2')
    for i in range(48):
        m = [random.randint(28, 99) for _ in range(3)]
        ok = min(m) >= 35
        ws.append([i + 1, NAMES[i % 12], *m, sum(m), sum(m) / 300, 'Pass' if ok else 'Reappear in one subject, contact the class teacher'])
        ws.cell(ws.max_row, 7).number_format = '0.0%'
        ws.cell(ws.max_row, 8).fill = PatternFill('solid', fgColor='FFC6EFCE' if ok else 'FFFFC7CE')
        ws.cell(ws.max_row, 8).alignment = Alignment(wrap_text=True)
    ws.freeze_panes = 'C4'
    ws.column_dimensions['B'].width = 20
    t = wb.create_sheet('Timetable')
    t.append(['Day', '9:00', '10:00', '11:15', '12:15'])
    for d in ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday']:
        t.append([d] + random.sample(['Maths', 'Physics', 'Chemistry', 'English', 'Hindi', 'Library'], 4))
    h = wb.create_sheet('Hidden workings')
    h.append(['secret'])
    h.sheet_state = 'hidden'
    wb.create_sheet('Empty')
    wb.save(path('marks.xlsx'))
    says('marks.xlsx', 'Asha Verma', 'Reappear', 'Timetable', '!secret')
    convert('marks.xlsx', 'xls', 'csv', 'pdf')
    expect['marks-lo.pdf'] = ['Asha Verma', 'Reappear', 'Library']
    expect['marks-lo.csv'] = ['Asha Verma', 'Reappear']


def salary():
    wb = Workbook()
    ws = wb.active
    ws.title = 'December'
    ws.append(['Employee', 'Joined', 'Basic', 'Allowance', 'Tax', 'Net pay', 'Paid on', 'Remarks'])
    for i, n in enumerate(NAMES):
        ws.append([n, date(2015 + i % 9, 1 + i, 3 + i), 45000 + i * 98765, 12500.5, -(i * 1500), f'=C{i + 2}+D{i + 2}+E{i + 2}', datetime(2026, 12, 31, 18, 30), 'On leave' if i == 4 else None])
        r = ws.max_row
        ws.cell(r, 2).number_format = 'dd-mmm-yyyy'
        ws.cell(r, 3).number_format = LAKH
        ws.cell(r, 4).number_format = '[$₹-4009] #,##0.00'
        ws.cell(r, 5).number_format = '#,##0;[Red](#,##0)'
        ws.cell(r, 7).number_format = 'dd/mm/yyyy hh:mm AM/PM'
    ws['K40'] = 'far away'
    wb.save(path('salary.xlsx'))
    says('salary.xlsx', '10,32,650', '₹ 12,500.50', '(1,500)', '31/12/2026 06:30 PM', '03-Jan-2015', '=C2+D2+E2', 'far away')
    convert('salary.xlsx', 'xls', 'ods')
    convert_formulas = path('salary-lo.xls')
    assert os.path.exists(convert_formulas)
    subprocess.run(['soffice', '--headless', '--convert-to', 'xlsx', '--outdir', path('tmp'), convert_formulas], check=True, capture_output=True)
    shutil.move(path('tmp/salary-lo.xlsx'), path('salary-lo.xlsx'))
    # Saved by a program that works out the formulas, so the results are in the file.
    expect['salary-lo.xlsx'] = [w for w in expect['salary.xlsx'] if w[0] != '='] + ['57,500.50']
    expect['salary-lo.xls'] = expect['salary-lo.xlsx']
    expect['salary-lo.ods'] = 'error'


def big_sheet():
    wb = Workbook(write_only=True)
    ws = wb.create_sheet('Stock')
    ws.append(['Item code', 'Description', 'Quantity', 'Rate', 'Updated'])
    for i in range(12000):
        ws.append([f'ITM-{i:05}', f'Part number {i} for the store', i * 7 % 500, round(i * 1.37, 2), date(2026, 1 + i % 12, 1 + i % 28)])
    wb.save(path('stock-12000-rows.xlsx'))
    says('stock-12000-rows.xlsx', 'ITM-11999')


def old_xls():
    wb = xlwt.Workbook()
    ws = wb.add_sheet('Attendance')
    bold = xlwt.easyxf('font: bold on; pattern: pattern solid, fore_colour light_yellow')
    day = xlwt.easyxf(num_format_str='DD/MM/YYYY')
    for i, h in enumerate(['Date', 'Name', 'Present', 'Hours', 'Note']):
        ws.write(0, i, h, bold)
    for r in range(1, 400):
        ws.write(r, 0, date(2026, 1 + r % 12, 1 + r % 28), day)
        ws.write(r, 1, NAMES[r % 12])
        ws.write(r, 2, r % 5 != 0)
        ws.write(r, 3, 7.5 if r % 3 else 8)
        # Long strings of both widths, so the shared strings cross record boundaries.
        ws.write(r, 4, f'Row {r}: ' + ('उपस्थिति ' if r % 7 == 0 else 'on time ') * (r % 40))
    ws.write_merge(402, 403, 0, 4, 'Merged remark at the end')
    wb.save(path('attendance.xls'))
    says('attendance.xls', '02/02/2026', 'TRUE', 'उपस्थिति', 'Merged remark at the end', 'Row 399:')


def text_tables():
    with open(path('contacts.csv'), 'w', encoding='utf-8-sig', newline='') as f:
        f.write('Name,Phone,Address\r\n"Verma, Asha",98765 43210,"12, Lake Road\nPune"\r\nRohit,"","He said ""call later"""\r\n')
    says('contacts.csv', 'Verma, Asha', '12, Lake Road', 'He said "call later"')
    with open(path('semicolon.csv'), 'w', encoding='utf-8') as f:
        f.write('Item;Price\nPen;10,50\nBook;1.200,00\n')
    says('semicolon.csv', '1.200,00')
    shutil.copy(path('contacts.csv'), path('really-csv.xls'))
    says('really-csv.xls', 'Verma, Asha')


# Presentations

def lecture():
    p = Presentation()
    p.slide_width, p.slide_height = Inches(13.333), Inches(7.5)
    s = p.slides.add_slide(p.slide_layouts[0])
    s.shapes.title.text = 'Photosynthesis'
    s.placeholders[1].text = 'Biology, unit 3\nDr. Meera Iyer'
    s = p.slides.add_slide(p.slide_layouts[1])
    s.shapes.title.text = 'What the leaf needs'
    tf = s.placeholders[1].text_frame
    tf.text = 'Light from the sun'
    for t, l in [('Mostly red and blue', 1), ('Green is reflected', 1), ('Water from the roots', 0), ('Carbon dioxide', 0), ('Through the stomata', 1)]:
        q = tf.add_paragraph()
        q.text, q.level = t, l
    s.notes_slide.notes_text_frame.text = 'Ask the class why leaves look green.'
    s = p.slides.add_slide(p.slide_layouts[5])
    s.shapes.title.text = 'The two stages'
    for i, (t, c) in enumerate([('Light reactions', (0, 112, 60)), ('Calvin cycle', (192, 80, 20))]):
        b = s.shapes.add_shape([MSO_SHAPE.ROUNDED_RECTANGLE, MSO_SHAPE.RIGHT_ARROW][i], Inches(1 + i * 6), Inches(2), Inches(5), Inches(2))
        b.fill.solid()
        b.fill.fore_color.rgb = RGBColor(*c)
        b.text_frame.text = t
        b.text_frame.paragraphs[0].runs[0].font.size = Pt(28)
        b.text_frame.paragraphs[0].alignment = PP_ALIGN.CENTER
        b.text_frame.vertical_anchor = MSO_ANCHOR.MIDDLE
    s.shapes.add_picture(photo(600, 400, 'leaf'), Inches(1), Inches(4.4), Inches(3.6))
    s.shapes.add_connector(1, Inches(6), Inches(5), Inches(12), Inches(6.5))
    o = s.shapes.add_shape(MSO_SHAPE.OVAL, Inches(9), Inches(4.6), Inches(2.4), Inches(1.4))
    o.rotation = 20
    s = p.slides.add_slide(p.slide_layouts[5])
    s.shapes.title.text = 'Compared'
    t = s.shapes.add_table(4, 3, Inches(1), Inches(1.8), Inches(11), Inches(3)).table
    for r, row in enumerate([['', 'Light reactions', 'Calvin cycle'], ['Where', 'Thylakoid', 'Stroma'], ['Needs', 'Light, water', 'CO2, ATP'], ['Gives', 'Oxygen, ATP', 'Sugar']]):
        for c, v in enumerate(row):
            t.cell(r, c).text = v
    s = p.slides.add_slide(p.slide_layouts[5])
    s.shapes.title.text = 'Rate and light'
    d = CategoryChartData()
    d.categories = ['Low', 'Medium', 'High']
    d.add_series('Rate', (2, 7, 9))
    s.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED, Inches(2), Inches(2), Inches(8), Inches(4.5), d)
    hidden = p.slides.add_slide(p.slide_layouts[5])
    hidden.shapes.title.text = 'Not for students'
    hidden._element.set('show', '0')
    p.core_properties.title = 'PowerPoint Presentation'
    p.save(path('lecture.pptx'))
    for kind in [XL_CHART_TYPE.PIE, XL_CHART_TYPE.LINE_MARKERS, XL_CHART_TYPE.BAR_STACKED]:
        s = p.slides.add_slide(p.slide_layouts[6])
        d = CategoryChartData(number_format='#,##0')
        d.categories = ['North', 'South', 'East', 'West']
        for n in ['2025', '2026'][:1 if kind == XL_CHART_TYPE.PIE else 2]:
            d.add_series(n, [random.randint(1000, 9000) for _ in range(4)])
        c = s.shapes.add_chart(kind, Inches(1), Inches(.5), Inches(11), Inches(6.5), d).chart
        c.has_legend = True
    p.save(path('lecture.pptx'))
    says('lecture.pptx', 'Photosynthesis', 'Medium', 'Green is reflected', 'Thylakoid', 'Ask the class why', '!Not for students')
    convert('lecture.pptx', 'pptx', 'ppt', 'pdf')
    expect['lecture-lo.ppt'] = ['Photosynthesis', 'Green is reflected', 'Light reactions']
    expect['lecture-lo.pdf'] = ['Photosynthesis', 'Green is reflected', 'Thylakoid']


def pitch():
    """4 by 3, a dark background, grouped shapes, small print, Hindi."""
    p = Presentation()
    for i in range(12):
        s = p.slides.add_slide(p.slide_layouts[6])
        s.background.fill.solid()
        s.background.fill.fore_color.rgb = RGBColor(24, 32, 56)
        box = s.shapes.add_textbox(Inches(.5), Inches(.4), Inches(9), Inches(1))
        r = box.text_frame.paragraphs[0].add_run()
        r.text = f'Quarter {i % 4 + 1} review' if i % 2 else 'तिमाही समीक्षा'
        r.font.size, r.font.bold, r.font.color.rgb = Pt(36), True, RGBColor(255, 220, 120)
        g = s.shapes.add_group_shape()
        for k in range(3):
            c = g.shapes.add_shape(MSO_SHAPE.RECTANGLE, Inches(.5 + k * 3.1), Inches(2), Inches(2.9), Inches(3))
            c.text_frame.word_wrap = True
            c.text_frame.text = f'Region {k + 1}\nSales grew by {random.randint(2, 30)}% over last year'
        g.left, g.top, g.width, g.height = Emu(g.left), Emu(int(g.top * 1.1)), Emu(int(g.width * .95)), Emu(int(g.height * .8))
    p.save(path('review.pptx'))
    says('review.pptx', 'तिमाही समीक्षा', 'Sales grew by')
    convert('review.pptx', 'ppt', 'pdf')


# Text documents

def notice():
    d = docx.Document()
    d.core_properties.title = 'Word Document'
    d.add_heading('Office circular: work from home', 0)
    d.add_paragraph('All staff may work from home on Fridays from 1 January 2027. Managers will share the roster every Wednesday.')
    for t in ['Inform your manager a day before.', 'Join the 10 am call.', 'Keep your phone reachable.']:
        d.add_paragraph(t, style='List Number')
    t = d.add_table(rows=1, cols=3)
    t.style = 'Table Grid'
    for c, v in zip(t.rows[0].cells, ['Team', 'Days', 'Contact']):
        c.text = v
    for n in NAMES[:4]:
        for c, v in zip(t.add_row().cells, ['Accounts', 'Friday', n]):
            c.text = v
    d.add_picture(photo(500, 300, 'stamp'), width=docx.shared.Cm(6))
    d.save(path('circular.docx'))
    says('circular.docx', 'work from home', 'Join the 10 am call.', 'Kabir Khan')
    convert('circular.docx', 'doc', 'odt', 'rtf', 'pdf', 'docx')


def hindi():
    d = docx.Document()
    d.add_heading('परीक्षा सूचना', 1)
    d.add_paragraph('सभी विद्यार्थियों को सूचित किया जाता है कि वार्षिक परीक्षा 2 मार्च से आरंभ होगी। अपना प्रवेश पत्र साथ लाएँ।')
    d.save(path('suchna.docx'))
    says('suchna.docx', 'वार्षिक परीक्षा', 'प्रवेश पत्र')
    convert('suchna.docx', 'odt', 'rtf', 'doc')


def report():
    d = docx.Document()
    st = d.styles['Normal']
    st.font.name, st.font.size = 'Times New Roman', DPt(12)
    words = 'the report studies how small shops keep their records and shows that most of them lose time every week because bills are written twice'.split()
    for c in range(1, 26):
        d.add_heading(f'Chapter {c}', 1)
        for _ in range(9):
            d.add_paragraph(' '.join(random.choice(words) for _ in range(95)).capitalize() + '.')
    d.save(path('project-report.docx'))
    says('project-report.docx', 'Chapter 25')
    convert('project-report.docx', 'pdf', 'odt')


def scan():
    im = [Image.open(photo(1240, 1754, f'Page {i}')).convert('RGB') for i in range(1, 4)]
    im[0].save(path('scan.pdf'), save_all=True, append_images=im[1:])
    expect['scan.pdf'] = []


def locked():
    """Salary slips and bank statements come with a password. Every locked file opens with 'asha1990'."""
    import pikepdf
    with pikepdf.open(path('circular-lo.pdf')) as pdf:
        pdf.save(path('salary-slip-locked.pdf'), encryption=pikepdf.Encryption(user='asha1990', owner='owner', R=6))
        pdf.save(path('statement-locked-old.pdf'), encryption=pikepdf.Encryption(user='asha1990', owner='owner', R=3, aes=False, metadata=False))
    expect['salary-slip-locked.pdf'] = expect['statement-locked-old.pdf'] = 'error'


def odd():
    """Names that say nothing or the wrong thing, and files that are broken."""
    for source, name in [('circular.docx', 'DOC-20261226-WA0003.doc'), ('circular-lo.doc', 'letter.docx'), ('lecture.pptx', 'file'), ('marks.xlsx', 'download.bin'), ('circular-lo.pdf', 'image.docx'), ('circular-lo.rtf', 'notice.doc')]:
        shutil.copy(path(source), path(name))
        expect[name] = expect[source]
    data = open(path('circular.docx'), 'rb').read()
    open(path('cut-off.docx'), 'wb').write(data[:len(data) // 2])
    open(path('cut-off.xlsx'), 'wb').write(open(path('marks.xlsx'), 'rb').read()[:3000])
    open(path('cut-off.pptx'), 'wb').write(open(path('lecture.pptx'), 'rb').read()[:9000])
    open(path('cut-off.xls'), 'wb').write(open(path('attendance.xls'), 'rb').read()[:4000])
    open(path('cut-off.ppt'), 'wb').write(open(path('lecture-lo.ppt'), 'rb').read()[:6000])
    open(path('empty.docx'), 'wb').write(b'')
    open(path('noise.pdf'), 'wb').write(b'%PDF-1.7\n' + random.randbytes(4000))
    open(path('noise.xls'), 'wb').write(random.randbytes(6000))
    open(path('video.mp4'), 'wb').write(b'\0\0\0\x18ftypmp42' + random.randbytes(4000))
    shutil.make_archive(path('archive'), 'zip', OUT, 'contacts.csv')
    for n in ['cut-off.docx', 'cut-off.xlsx', 'cut-off.pptx', 'cut-off.xls', 'cut-off.ppt', 'empty.docx', 'noise.pdf', 'noise.xls', 'video.mp4', 'archive.zip']:
        expect[n] = 'error'


for make in [marks, salary, big_sheet, old_xls, text_tables, lecture, pitch, notice, hindi, report, scan, locked, odd]:
    make()
shutil.rmtree(path('tmp'), ignore_errors=True)
json.dump(expect, open(path('expect.json'), 'w'), ensure_ascii=False, indent=1)
print(len(expect), 'files')

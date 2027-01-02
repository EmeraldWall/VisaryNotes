"""Checks the calculator against LibreOffice: cells of a workbook are changed by the app and, separately, by openpyxl
with LibreOffice working out the results. Both must come to the same values.

Usage: dotnet build -c Release tests/pages && python3 tests/corpus/calc.py <empty folder>
Needs openpyxl and LibreOffice (soffice).
"""
import datetime
import os
import subprocess
import sys

from openpyxl import Workbook, load_workbook

OUT = os.path.abspath(sys.argv[1])
os.makedirs(OUT, exist_ok=True)
HERE = os.path.dirname(os.path.abspath(__file__))

wb = Workbook()
ws = wb.active
ws.title = 'Marks'
ws.append(['Roll', 'Name', 'Maths', 'Physics', 'Total', 'Percent', 'Grade', 'Running', 'Joined'])
people = [('Asha', 91, 84.5), ('Rohit', 38, 61), ('Meera', 77, None), ('Kabir', 'AB', 55), ('Sana', 64, 64), ('Dev', 12.25, 20), ('Nisha', 88, 97), ('Arjun', 45, 39)]
for i, (name, maths, physics) in enumerate(people):
    r = i + 2
    ws.append([i + 1, name, maths, physics, f'=SUM(C{r}:D{r})', f'=E{r}/200', f'=IF(F{r}>=0.75,"A",IF(F{r}>=0.5,"B","Fail"))',
               f'=E{r}' if i == 0 else f'=H{r - 1}+E{r}', datetime.datetime(2027, 1, 5 + i)])
other = wb.create_sheet('Fee plan')
for row in [('Grade', 'Fee', 'Note'), ('A', 1000, 'scholar'), ('B', 2500, 'usual'), ('Fail', 4000, 'repeat'), (0, 10, 'low'), (50, 20, 'mid'), (80, 30, 'high')]:
    other.append(row)
for n, f in enumerate('''AVERAGE(Marks!C2:C9)|MIN(Marks!E:E)|MAX(Marks!E2:E9)|COUNT(Marks!C2:C9)|COUNTA(Marks!C2:D9)|COUNTBLANK(Marks!C2:D9)
SUMIF(Marks!G2:G9,"A",Marks!E2:E9)|COUNTIF(Marks!C2:C9,">=45")|COUNTIF(Marks!B2:B9,"*a")|AVERAGEIF(Marks!G2:G9,"<>Fail",Marks!E2:E9)
SUMIFS(Marks!E2:E9,Marks!C2:C9,">40",Marks!D2:D9,"<90")|COUNTIFS(Marks!G2:G9,"B",Marks!C2:C9,">50")|SUMPRODUCT(Marks!C2:C9,Marks!D2:D9)
VLOOKUP(Marks!G2,A2:C4,2,FALSE)|VLOOKUP(Marks!C2,A5:C7,3)|VLOOKUP("none",A2:C4,2,FALSE)|INDEX(B2:B4,MATCH(Marks!G3,A2:A4,0))|IFERROR(VLOOKUP("x",A2:B4,2,0),"-")
ROUND(Marks!E2/7,2)|ROUNDUP(Marks!E2/7,1)|ROUNDDOWN(Marks!E2/7,0)|INT(-Marks!C2/4)|MOD(-Marks!C2,7)|ABS(Marks!D3-Marks!C2)|SQRT(Marks!C2)|-Marks!C2^2|2^-1*Marks!C2
LARGE(Marks!E2:E9,2)|SMALL(Marks!E2:E9,2)|RANK(Marks!E2,Marks!E2:E9)|MEDIAN(Marks!E2:E9)|STDEV(Marks!E2:E9)|VARP(Marks!E2:E9)|PRODUCT(Marks!C2,Marks!D2)
Marks!B2&" got "&Marks!C2|CONCATENATE(LEFT(Marks!B2,2),"-",RIGHT(Marks!G2,1),MID(Marks!B3,2,3))|LEN(Marks!B2)|UPPER(Marks!B2)|PROPER("ravi "&LOWER(Marks!B2))|TRIM("  a   b ")&Marks!C2
IF(AND(Marks!C2>50,Marks!D2>50),"both","no")|OR(Marks!C2>95,Marks!D2>95)|NOT(Marks!C2>50)|Marks!C2/0|Marks!C2/Marks!D4|Marks!C5+1|IF(Marks!C5="ab",1,2)|Marks!C2=Marks!C6
YEAR(Marks!I2)+Marks!C2*0|MONTH(EDATE(Marks!I2,Marks!C2))|DAY(EOMONTH(Marks!I2,Marks!C2))|WEEKDAY(Marks!I2+Marks!C2,2)|DATE(2027,Marks!C2,31)|TEXT(Marks!I2+Marks!C2,"dd/mm/yyyy")|TEXT(Marks!E2*1000,"#,##0.00")
PMT(0.09/12,60,-Marks!E2*1000)|CHOOSE(MOD(Marks!C2,3)+1,"x","y","z")|SUBTOTAL(9,Marks!E2:E9)|SUM(Marks!C2:C9,Marks!D2,5)|SUM(Marks!C2%,1)|HLOOKUP("Maths",Marks!A1:D9,2,0)|MATCH(Marks!C2,A5:A7)|CEILING(Marks!E2,5)|FLOOR(Marks!E2,5)
MAX(Marks!C2:D9)-MIN(Marks!C2:D9)|SUBSTITUTE(Marks!B2,"a","o")|EXACT(Marks!B2,"Zoya")|VALUE("12.5")+Marks!C2|TRUNC(-Marks!E2/7,1)|SUM(Marks!C2:INDEX(Marks!C2:C9,3))|IF(Marks!C2>50,,3)|1=1.0|"a"<"B"|Marks!C2>"a"|ISNUMBER(Marks!C5)'''.replace('\n', '|').split('|')):
    other.cell(row=n + 1, column=5, value='=' + f)
formulas = n + 1
wb.save(os.path.join(OUT, 'plain.xlsx'))


def office(name, folder):
    subprocess.run(['soffice', '--headless', '--convert-to', 'xlsx:Calc MS Excel 2007 XML', '--outdir', os.path.join(OUT, folder), os.path.join(OUT, name)], check=True, capture_output=True)
    return os.path.join(OUT, folder, name)


start = office('plain.xlsx', 'start')
edits = [('Marks', 'C2', 52), ('Marks', 'D3', 99.5), ('Marks', 'C5', 41), ('Marks', 'B2', 'Zoya'), ('Marks', 'D9', None), ('Fee plan', 'B3', 2750)]
again = load_workbook(os.path.join(OUT, 'plain.xlsx'))
for sheet, cell, value in edits:
    again[sheet][cell] = value
again.save(os.path.join(OUT, 'changed.xlsx'))
right = load_workbook(office('changed.xlsx', 'right'), data_only=True)

mine = os.path.join(OUT, 'mine.xlsx')
subprocess.run(['dotnet', 'run', '--no-build', '-c', 'Release', '--project', os.path.join(HERE, '..', 'pages'), '--', '--cells', start, mine]
               + [f'{["Marks", "Fee plan"].index(s)}!{c}={"" if v is None else v}' for s, c, v in edits], check=True)
got = load_workbook(mine, data_only=True)

wrong = unknown = 0
for sheet in right.sheetnames:
    for row in right[sheet].iter_rows():
        for cell in row:
            a, b = cell.value, got[sheet][cell.coordinate].value
            formula = other[cell.coordinate].value if sheet == 'Fee plan' else ws[cell.coordinate].value
            if b is None and a is not None and str(formula).startswith('='):
                unknown += 1
                print('left to Excel', formula)
            elif a != b and not (isinstance(a, (int, float)) and isinstance(b, (int, float)) and abs(a - b) <= 1e-9 * max(1, abs(a))) and not (a in (None, '') and b in (None, '')):
                wrong += 1
                print('WRONG', sheet, cell.coordinate, formula, 'LibreOffice', repr(a), 'app', repr(b))
print(formulas, 'formulas,', wrong, 'wrong,', unknown, 'left to Excel')
office('mine.xlsx', 'reopened')
sys.exit(wrong > 0)

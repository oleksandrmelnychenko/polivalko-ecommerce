"""Write a native Excel row outline. Identifiers and labels are always literal strings."""
from io import BytesIO

import xlsxwriter

MONEY = '#,##0.00;[Red](#,##0.00);0.00'
QUANTITY = '#,##0.###;[Red](#,##0.###);0'
PERCENT = '0.0%;[Red](0.0%);0.0%'
COLUMNS = [
    ("Чистий обсяг продажів, грн", MONEY), ("Кількість", QUANTITY), ("Середня ціна, грн", MONEY),
    ("Маржа", PERCENT), ("Залишок, од.", QUANTITY), ("Залишок за ціною закупівлі, грн", MONEY),
    ("Запас, міс.", "0.0"),
]


def values(pair, lengths):
    result = []
    for i, (current, prior) in enumerate(zip(*(item.metrics(days) for item, days in zip(pair, lengths)))):
        delta = None
        if current is not None and prior is not None:
            if i == 3:
                delta = (current - prior) * 100
            elif prior:
                delta = (current - prior) / abs(prior)
        result.extend((current, prior, delta))
    return result


def workbook(groups, periods, summarize):
    target = BytesIO()
    lengths = [(end - start).days + 1 for start, end in periods]
    with xlsxwriter.Workbook(target, {"in_memory": True, "strings_to_formulas": False,
                                      "strings_to_urls": False}) as book:
        sheet = book.add_worksheet("Постачальники")
        sheet.hide_gridlines(2)
        sheet.outline_settings(True, False)
        sheet.freeze_panes(5, 3)
        sheet.set_landscape()
        sheet.repeat_rows(0, 4)
        sheet.set_zoom(85)
        sheet.set_column(0, 0, 43)
        sheet.set_column(1, 2, 17)
        sheet.set_column(3, 3, 8)
        sheet.set_column(4, 24, 16)
        sheet.set_column(25, 26, 12)

        def style(**props):
            return book.add_format(dict(font_name="Calibri", font_size=11, valign="vcenter", **props))

        title = style(bg_color="#20252C", font_color="white", bold=True)
        note = style(font_color="#475569", text_wrap=True)
        head = style(bg_color="#344154", font_color="white", bold=True, align="center", text_wrap=True)
        sub = style(bg_color="#E2E8F0", font_color="#263342", align="center", bold=True)
        formats = ["General", "@", "@", "General"]
        for i, (_, number) in enumerate(COLUMNS):
            formats.extend([number, number, "0.0" if i == 3 else PERCENT])
        formats.extend(["0", "0"])
        styles = [[style(bg_color=bg, font_color=fg, bold=bold, num_format=num, indent=int(not bold and col == 0),
                         bottom=1, bottom_color="#E1E6ED")
                   for col, num in enumerate(formats)]
                  for bg, fg, bold in (("#FFFFFF", "#303947", False), ("#EEF3F7", "#172233", True),
                                       ("#D1E7DE", "#152E25", True))]
        sheet.set_row(0, 26)
        sheet.merge_range("A1:C1", "Продажі за постачальниками", title)
        for i, (start, end) in enumerate(periods):
            label = "Період" if i == 0 else "Торік"
            sheet.merge_range(0, 4 + i * 3, 0, 6 + i * 3,
                              f"{label}  {start:%d.%m.%Y} – {end:%d.%m.%Y}", title)
        sheet.set_row(1, 32)
        sheet.set_row(2, 33)
        sheet.merge_range("A2:C3", "Натисніть + ліворуч від постачальника, щоб побачити коди й артикули. "
                          "Рівень 2 розгортає всіх.", note)
        sheet.merge_range("E2:J2", "Постачальник на кінець вибраного періоду для обох років. Продажі й кількість "
                          "враховують повернення. Ранг визначено за чистим обсягом продажів.", note)
        sheet.merge_range("E3:J3", "Порожні клітинки означають неповні дані, різні одиниці або відсутність бази "
                          "для порівняння. Запас у місяцях розраховано за темпом продажів кожного періоду.", note)
        sheet.set_row(3, 31)
        sheet.set_row(4, 20)
        for col, text in enumerate(("Постачальник / товар", "Код", "Артикул", "Од.")):
            sheet.merge_range(3, col, 4, col, text, head)
        for i, (text, _) in enumerate(COLUMNS):
            col = 4 + i * 3
            sheet.merge_range(3, col, 3, col + 2, text, head)
            sheet.write_row(4, col, ["Період", "Торік", "Δ, в. п." if i == 3 else "Δ, %"], sub)
        sheet.merge_range("Z4:AA4", "Ранг постачальника", head)
        sheet.write_row("Z5", ["Період", "Торік"], sub)

        def write(index, row, level, ranks=(None, None)):
            options = ({"level": 1, "hidden": True}, {"collapsed": True}, {})[level]
            sheet.set_row(index, 19 if not level else 22, None, options)
            cells = [*row[:4], *values(row[4:], lengths), *ranks]
            for col, (value, fmt) in enumerate(zip(cells, styles[level])):
                sheet.write(index, col, value, fmt)

        def summary(name, rows):
            units = {row[3] for row in rows}
            unit = next(iter(units)) if len(units) == 1 else ""
            return (name, "", "", unit, *(summarize([row[i] for row in rows], bool(unit)) for i in (4, 5)))

        totals = [summary(name, rows) for name, rows in groups.items()]
        write(5, summary("Усього", totals), 2)
        rankings = [{value: i + 1 for i, value in enumerate(sorted({r[col].sales for r in totals}, reverse=True))}
                    for col in (4, 5)]
        index = 6
        for row in sorted(totals, key=lambda r: (-r[4].sales, r[0].casefold())):
            write(index, row, 1, (rankings[0][row[4].sales], rankings[1][row[5].sales]))
            index += 1
            for item in sorted(groups[row[0]], key=lambda r: (-r[4].sales, r[1], r[0].casefold())):
                write(index, item, 0)
                index += 1
    return target.getvalue()

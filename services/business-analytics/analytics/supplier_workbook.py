"""Write a native Excel row outline. Identifiers and labels are always literal strings."""
from io import BytesIO

import xlsxwriter

MONEY = '#,##0.00;(#,##0.00);0.00'
QUANTITY = '#,##0.###;(#,##0.###);0'
PERCENT = '0.0%;(0.0%);0.0%'
COLUMNS = [
    ("Чистий обсяг продажів, грн", MONEY, 16, "Δ, %"),
    ("Кількість", QUANTITY, 12, "Δ, %"),
    ("Розрахункова маржа", PERCENT, 12, "Δ, в. п."),
    ("Покриття за сумою", PERCENT, 12, None),
    ("Достовірність маржі", "@", 19, None),
    ("Залишок на кінець, од.", QUANTITY, 13, "Δ, %"),
    ("Достовірність залишку", "@", 20, None),
    ("Залишок за ціною закупівлі, грн", MONEY, 16, "Δ, %"),
    ("Запас, міс.", "0.0", 12, "Δ, %"),
    ("Середня ціна, грн", MONEY, 14, "Δ, %"),
    ("Маржа за обліком", PERCENT, 12, "Δ, в. п."),
    ("Ранг постачальника", "0", 12, None),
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


def displayed_values(pair, lengths):
    original = values(pair, lengths)
    (current, prior), coverage, quality = zip(*(item.estimate() for item in pair))
    delta = (current - prior) * 100 if current is not None and prior is not None else None
    return [*original[:6], current, prior, delta, *coverage, *quality, *original[12:15],
            *(r.stock_status for r in pair), *original[15:], *original[6:12]]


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
        sheet.set_column(0, 0, 48)
        sheet.set_column(1, 2, 17)
        sheet.set_column(3, 3, 8)
        sheet.fit_to_pages(2, 0)
        sheet.repeat_columns(0, 2)

        def style(**props):
            return book.add_format({"font_name": "Calibri", "font_size": 10, "valign": "vcenter", **props})

        title = style(font_color="#20252C", bold=True, font_size=14)
        period = style(font_color="#344154", bold=True)
        note = style(font_color="#536070", text_wrap=True)
        head = style(font_color="#242A33", bold=True, align="center", text_wrap=True)
        rule = {"bottom": 1, "bottom_color": "#A5AFBC", "align": "center"}
        field = style(font_color="#242A33", bold=True, **rule)
        sub = style(font_color="#536070", **rule)
        formats = ["General", "@", "@", "General"]
        for text, number, width, delta in COLUMNS:
            col = len(formats)
            labels = ["Період", "Торік"]
            formats.extend([number, number])
            if delta:
                labels.append(delta)
                formats.append("0.0" if delta == "Δ, в. п." else PERCENT)
            sheet.set_column(col, len(formats) - 1, width)
            sheet.merge_range(3, col, 3, len(formats) - 1, text, head)
            sheet.write_row(4, col, labels, sub)
        levels = (("#404855", False, "#FFFFFF"), ("#252B34", True, "#E1E6ED"),
                  ("#10151C", True, "#8894A3"))
        styles = [[style(font_color=fg, bold=bold and (col == 0 or num != "@"), num_format=num,
                         indent=int(not bold and col == 0), align="right" if col >= 4 else "left",
                         text_wrap=col < 3, bottom=1 if bold else 0, bottom_color=line)
                   for col, num in enumerate(formats)]
                  for fg, bold, line in levels]
        whole = [style(font_color=fg, bold=bold, num_format='#,##0;(#,##0);0', align="right",
                       bottom=1 if bold else 0, bottom_color=line)
                 for fg, bold, line in levels]
        sheet.set_row(0, 26)
        sheet.merge_range("A1:C1", "Продажі за постачальниками", title)
        for i, (start, end) in enumerate(periods):
            label = "Період" if i == 0 else "Торік"
            sheet.merge_range(0, 4 + i * 3, 0, 6 + i * 3,
                              f"{label}  {start:%d.%m.%Y} – {end:%d.%m.%Y}", period)
        sheet.set_row(1, 28)
        sheet.set_row(2, 28)
        sheet.merge_range("A2:C2", "Натисніть «+» біля постачальника, щоб побачити товари. Рівень 2 розгортає всіх.", note)
        sheet.merge_range("A3:C3", "Порожня клітинка означає, що даних для розрахунку бракує. Нуль показано цифрою.", note)
        sheet.merge_range("E2:J2", "Для обох років узято постачальника на кінець вибраного періоду. "
                          "Продажі й кількість враховують повернення.", note)
        sheet.merge_range("E3:J3", "Ранг залежить від чистого обсягу продажів. Кількість і залишок підсумовано "
                          "лише для однакових одиниць виміру.", note)
        sheet.merge_range("K2:Q2", "Розрахунок враховує облікову собівартість або ціну останньої закупівлі "
                          "на дату продажу для того самого ФОПа, складу й одиниці.", note)
        sheet.merge_range("K3:Q3", "«Частково» означає маржу лише за позиціями з відомою ціною. Покриття показує "
                          "їхню частку в сумі продажів і повернень без урахування знака.", note)
        sheet.merge_range("R2:V2", "«Облік» означає залишок за складським реєстром. «За документами» враховує "
                          "інвентаризацію та подальший рух товару.", note)
        sheet.merge_range("R3:V3", "«Звірено» означає збіг із наступним обліковим залишком. "
                          "За розбіжності суму й кількість не показуємо.", note)
        sheet.set_row(3, 22)
        sheet.set_row(4, 18)
        for col, text in enumerate(("Постачальник / товар", "Код", "Артикул", "Од.")):
            sheet.merge_range(3, col, 4, col, text, field)

        def write(index, row, level, ranks=(None, None)):
            options = ({"level": 1, "hidden": True}, {"collapsed": True}, {})[level]
            lines = max((len(str(v)) + width - 1) // width for v, width in zip(row, (40, 15, 15)))
            sheet.set_row(index, max(18 if not level else 20, lines * 14), None, options)
            cells = [*row[:4], *displayed_values(row[4:], lengths), *ranks]
            for col, (value, fmt) in enumerate(zip(cells, styles[level])):
                if formats[col] == QUANTITY and value is not None and value == int(value):
                    fmt = whole[level]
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

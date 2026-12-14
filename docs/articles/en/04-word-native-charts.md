# A Word chart keeps two copies of its data

> How I spent an afternoon fixing "I updated the chart and Word still shows the old numbers"

If you have ever tried to update a native Word chart through OpenXML, you have probably hit this: you rewrite `c:v` in `chart1.xml`, open the document, and the chart looks exactly the same.

The reason is simple and a bit counter-intuitive: **a Word chart stores its data twice, and you only changed one copy.**

![A Word chart has two copies of its data](../images/fig-04-chart-en.png)

## 1. The symptom

A template contains a bar chart whose series name is a tag, `{{m:monthly-checks}}`. The service resolves the metric, computes ten categories, and writes them into the chart XML:

```xml
<c:ser>
  <c:cat><c:strRef><c:f>Sheet1!$A$2:$A$11</c:f><c:strCache>
    <c:pt idx="0"><c:v>2026-01</c:v></c:pt>
    ...
  </c:strCache></c:strRef></c:cat>
  <c:val><c:numRef><c:f>Sheet1!$B$2:$B$11</c:f><c:numCache>
    <c:pt idx="0"><c:v>15</c:v></c:pt>
    ...
  </c:numCache></c:numRef></c:val>
</c:ser>
```

Open the document: nothing changed. Right-click → *Edit Data*: the embedded spreadsheet still holds the old numbers.

## 2. Why

A chart inside a `.docx` is made of **two parts**:

| Part | Contents | Used by |
| --- | --- | --- |
| `chart1.xml` (ChartPart) | The chart's **appearance** plus `c:catCache` / `c:valCache` (cached values) | Rendering |
| `embeddings/Microsoft_Excel_Worksheet1.xlsx` | The chart's **data source** (an embedded workbook) | *Edit Data*, and recalculation |

The `c:f` element (`Sheet1!$B$2:$B$11`) is a **reference** into that embedded workbook. `c:valCache` is merely "what the values were last time".

So:

- change only the cache → Word may overwrite it from the workbook, or you keep seeing the old chart;
- change only the workbook → some Word versions do not re-render;
- **change both → reliable.**

## 3. The fix

### Step 1 — resolve the metric from the series name

The series name doubles as display text and as the binding key:

```csharp
private static readonly Regex Tag =
    new(@"^\{\{\s*m:([^}|]+?)\s*(?:\|\s*([^}]+?))?\s*\}\}$", RegexOptions.Compiled);
```

`{{m:monthly-checks|#,##0}}` → metric `monthly-checks`, format `#,##0`.

### Step 2 — rewrite categories and values

The important bit: **the category count changes**. Six categories in the template, ten today — you must rebuild the `c:pt` list completely and keep `c:ptCount` in sync:

```csharp
ReplaceCategories(ser, series.Categories);      // rebuild c:cat
ReplaceValues(ser, series.Values, formatCode);  // rebuild c:val + numFmt
ReplaceSeriesName(ser, metric.Name);
```

Do not forget the number format. The template may already be formatted as a percentage while your metric computes `0.8226` — without `numFmt` the chart shows `1`.

### Step 3 — write the embedded workbook back

This is the step people skip:

```csharp
private static void UpdateEmbeddedWorkbook(ChartPart chartPart, string? catFormula, string? valFormula,
    MetricSeries series, string? formatCode, List<string> warnings)
{
    var embedded = chartPart.Parts.Select(p => p.OpenXmlPart)
                                  .OfType<EmbeddedPackagePart>().FirstOrDefault();
    if (embedded is null) return;   // some charts carry no embedded data

    using var input = new MemoryStream();
    using (var src = embedded.GetStream()) src.CopyTo(input);
    input.Position = 0;

    using var wb = new XLWorkbook(input);            // ClosedXML
    var catCell = ParseCell(catFormula) ?? ("Sheet1", 2, 1);
    var valCell = ParseCell(valFormula) ?? ("Sheet1", 2, 2);

    for (var i = 0; i < series.Categories.Count; i++)
        FindSheet(wb, catCell.Sheet).Cell(catCell.Row + i, catCell.Column).Value = series.Categories[i];

    for (var i = 0; i < series.Values.Count; i++)
    {
        var cell = FindSheet(wb, valCell.Sheet).Cell(valCell.Row + i, valCell.Column);
        cell.Value = series.Values[i];
        if (!string.IsNullOrWhiteSpace(formatCode) && formatCode != "General")
            cell.Style.NumberFormat.Format = formatCode;   // keep "Edit Data" consistent too
    }

    using var output = new MemoryStream();
    wb.SaveAs(output);
    output.Position = 0;
    embedded.FeedData(output);   // replace the package part
}
```

`FeedData` is the final piece: it swaps the `EmbeddedPackagePart` stream.

## 4. Three pitfalls

**1. Parse the cell address from the formula — never hard-code `B2`.**

`c:f` may be `Sheet1!$B$2:$B$11` or `'Monthly Data'!$C$2:$C$31`. Sheet names with spaces or non-ASCII characters are quoted, and a literal `''` inside quotes means one apostrophe:

```csharp
private static readonly Regex CellRef =
    new(@"^(?:'((?:[^']|'')+)'|([^!]+))!\$?([A-Za-z]+)\$?(\d+)$", RegexOptions.Compiled);
```

**2. Fewer categories leaves stale points behind.**

Clear the children of `strCache` / `numCache` before rewriting. Only calling `SetAttributeValue` on `ptCount` produces a mismatch between the count and the actual nodes.

**3. Do not touch the chart type or style.**

Update **data and number format only**. Rewriting `c:barChart` → `c:lineChart`, or replacing `c:spPr`, throws away the colours, data labels and legend placement the template author tuned by hand.

## 5. How to verify

1. Generate, then right-click → *Edit Data*: the workbook must show the new numbers, in the same format as the chart;
2. Toggle a series off and on: if the chart redraws correctly, XML and workbook agree;
3. Add a unit test that parses `chart1.xml` from the output and asserts the point count equals the metric's category count and the values match.

```csharp
Assert.Equal(series.Categories.Count, valuePoints.Count);
Assert.Equal("15", valuePoints[0].Element(C + "v")!.Value);
```

## 6. One sentence

> A Word chart stores its data twice: the cache in `chart1.xml` and an embedded `.xlsx`.
> **Write both, and resolve the real cell address from the formula.**

---

*Part of a series on building a Word report engine in .NET: selection → tag replacement → table loops → **native charts** → conditional colouring → pushdown → snapshots → architecture trade-offs.*

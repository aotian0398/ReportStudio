using System.Runtime.InteropServices;

// Generates the demo Word template with native charts using Word COM.
// Run once on a machine with Microsoft Word: dotnet run --project tools/TemplateSeed

var outPath = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetFullPath("samples/巡检报告模板.docx");
var pdfPath = Path.ChangeExtension(outPath, ".pdf");
Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);

object appObject = null;
object docObject = null;
try
{
    var wordType = Type.GetTypeFromProgID("Word.Application") ?? throw new InvalidOperationException("未安装 Microsoft Word。");
    appObject = Activator.CreateInstance(wordType)!;
    dynamic app = appObject;
    app.Visible = false;
    app.DisplayAlerts = 0;

    docObject = app.Documents.Add();
    dynamic doc = docObject;
    dynamic sel = app.Selection;

    // page setup: A4, 2cm margins
    doc.PageSetup.PageWidth = 595.3;
    doc.PageSetup.PageHeight = 841.9;
    doc.PageSetup.TopMargin = 56.7;
    doc.PageSetup.BottomMargin = 56.7;
    doc.PageSetup.LeftMargin = 56.7;
    doc.PageSetup.RightMargin = 56.7;

    var normalStyle = doc.Styles[-1]; // wdStyleNormal
    normalStyle.Font.Name = "微软雅黑";
    normalStyle.Font.Size = 10.5;
    normalStyle.ParagraphFormat.SpaceAfter = 6;

    // ---------- cover ----------
    sel.ParagraphFormat.Alignment = 1;
    sel.Font.Name = "微软雅黑";
    sel.Font.Size = 24;
    sel.Font.Bold = 1;
    sel.Font.Color = 0x7E4E1F; // BGR for #1F4E7E
    sel.TypeText("设备状态巡检报告");
    sel.TypeParagraph();

    sel.Font.Size = 11;
    sel.Font.Bold = 0;
    sel.Font.Color = 0x666666;
    sel.ParagraphFormat.SpaceAfter = 4;
    sel.TypeText("报告编号：{{p:reportNo}}        统计周期：{{p:period}}");
    sel.TypeParagraph();
    sel.ParagraphFormat.SpaceAfter = 18;
    sel.TypeText("生成日期：{{now|yyyy年M月d日}}");
    sel.TypeParagraph();

    sel.ParagraphFormat.Alignment = 3;
    sel.Font.Color = 0x333333;
    sel.Font.Size = 10.5;
    sel.ParagraphFormat.SpaceAfter = 12;
    sel.TypeText("本次共检测 {{m:m_total}} 台设备，其中合格 {{m:m_pass}} 台、不合格 {{m:m_fail}} 台、复检 {{m:m_review}} 台；" +
                 "合格率 {{m:m_rate}}，累计缺陷 {{m:m_defects}} 项，平均每台 {{m:m_avg_defect}} 项缺陷。");
    sel.TypeParagraph();

    // ---------- detail table ----------
    AddHeading(sel, "一、设备检测明细");

    dynamic table = doc.Tables.Add(sel.Range, 2, 7);
    table.Borders.InsideLineStyle = 1;
    table.Borders.OutsideLineStyle = 1;
    table.Borders.InsideColor = 0xBFBFBF;
    table.Borders.OutsideColor = 0x7E4E1F;
    table.Rows[1].HeadingFormat = -1;
    table.Rows[1].Shading.BackgroundPatternColor = 0xF3E2D9; // light blue (BGR)
    table.Rows[1].Range.Font.Bold = 1;
    table.Rows[1].Range.Font.Size = 9.5;
    table.Rows[1].Range.ParagraphFormat.Alignment = 1;
    table.Rows[2].Range.Font.Size = 9;
    table.Rows[2].Range.ParagraphFormat.Alignment = 1;

    var headers = new[] { "序号", "设备编号", "设备名称", "所属站点", "月份", "检测日期", "检测结论" };
    for (var i = 0; i < headers.Length; i++)
        table.Cell(1, i + 1).Range.Text = headers[i];

    table.Cell(2, 1).Range.Text = "{{#t:ds_devices}}{{t:ds_devices.__index}}";
    table.Cell(2, 2).Range.Text = "{{t:ds_devices.设备编号}}";
    table.Cell(2, 3).Range.Text = "{{t:ds_devices.设备名称}}";
    table.Cell(2, 4).Range.Text = "{{t:ds_devices.所属站点}}";
    table.Cell(2, 5).Range.Text = "{{t:ds_devices.月份}}";
    table.Cell(2, 6).Range.Text = "{{t:ds_devices.检测日期}}";
    table.Cell(2, 7).Range.Text = "{{t:ds_devices.检测结论}}";

    // Fixed widths keep device ids on one line; header row repeats on each page.
    table.AllowAutoFit = false;
    table.AutoFitBehavior(0);
    var widths = new[] { 32f, 92f, 78f, 66f, 60f, 76f, 58f };
    for (var i = 0; i < widths.Length; i++) table.Columns[i + 1].Width = widths[i];

    sel.EndKey(6);
    sel.TypeParagraph();

    // ---------- charts ----------
    AddHeading(sel, "二、月度送检趋势");
    AddChart(doc, sel, 51, "月度送检量", "{{m:m_monthly}}", 430, 230);
    sel.EndKey(6);
    sel.TypeParagraph();
    sel.Font.Size = 9;
    sel.Font.Color = 0x777777;
    sel.ParagraphFormat.Alignment = 1;
    sel.TypeText("图 1  2026 年各月设备送检数量（数据来自「设备巡检明细」）");
    sel.TypeParagraph();

    AddHeading(sel, "三、检测结论分布");
    AddChart(doc, sel, 5, "检测结论占比", "{{m:m_results}}", 430, 230);
    sel.EndKey(6);
    sel.TypeParagraph();
    sel.Font.Size = 9;
    sel.Font.Color = 0x777777;
    sel.ParagraphFormat.Alignment = 1;
    sel.TypeText("图 2  检测结论构成（原生 Word 图表，可右键“编辑数据”查看明细）");
    sel.TypeParagraph();

    AddHeading(sel, "四、站点分布");
    AddChart(doc, sel, 51, "各站点送检量", "{{m:m_stations}}", 430, 230);
    sel.EndKey(6);
    sel.TypeParagraph();

    // footer
    var footer = doc.Sections[1].Footers[1];
    footer.Range.Text = "ReportStudio 自动生成 · 第  页";
    var fieldPrefix = "ReportStudio 自动生成 · 第 ";
    var fieldRange = doc.Sections[1].Footers[1].Range;
    fieldRange.SetRange(fieldPrefix.Length, fieldPrefix.Length);
    doc.Fields.Add(fieldRange, 33); // wdFieldPage

    doc.SaveAs2(outPath, 16); // wdFormatDocumentDefault (.docx)
    doc.ExportAsFixedFormat(pdfPath, 17); // wdExportFormatPDF, for visual check
    Console.WriteLine("OK " + outPath);
}
finally
{
    if (docObject is not null)
    {
        try { ((dynamic)docObject).Close(false); } catch { }
        Marshal.ReleaseComObject(docObject);
    }
    if (appObject is not null)
    {
        try { ((dynamic)appObject).Quit(false); } catch { }
        Marshal.ReleaseComObject(appObject);
    }
    GC.Collect();
    GC.WaitForPendingFinalizers();
}

static void AddHeading(dynamic sel, string text)
{
    sel.ParagraphFormat.Alignment = 0;
    sel.ParagraphFormat.SpaceBefore = 14;
    sel.ParagraphFormat.SpaceAfter = 8;
    sel.Font.Name = "微软雅黑";
    sel.Font.Size = 14;
    sel.Font.Bold = 1;
    sel.Font.Color = 0x7E4E1F;
    sel.TypeText(text);
    sel.TypeParagraph();
    sel.Font.Bold = 0;
    sel.Font.Size = 10.5;
    sel.Font.Color = 0x333333;
    sel.ParagraphFormat.SpaceBefore = 0;
    sel.ParagraphFormat.SpaceAfter = 6;
}

static void AddChart(dynamic doc, dynamic sel, int chartType, string title, string seriesTag, float width, float height)
{
    dynamic shape = doc.InlineShapes.AddChart2(-1, chartType, sel.Range);
    dynamic chart = shape.Chart;
    chart.HasTitle = true;
    chart.ChartTitle.Text = title;
    chart.ChartTitle.Font.Name = "微软雅黑";
    chart.ChartTitle.Font.Size = 12;

    // The default chart starts with three series; keep only the first one.
    while ((int)chart.SeriesCollection().Count > 1)
        chart.SeriesCollection(2).Delete();
    chart.SeriesCollection(1).Name = seriesTag;

    if (chartType == 5)
    {
        chart.ChartTitle.Text = title + " " + seriesTag;
        chart.HasLegend = true;
        chart.Legend.Position = -4152; // right
        chart.ApplyDataLabels(2);     // values
    }
    else
    {
        chart.HasLegend = false;
    }
    shape.Width = width;
    shape.Height = height;

    // Adding a chart opens its data sheet; close it before inserting the next one.
    try
    {
        dynamic data = chart.ChartData;
        data.Workbook.Close();
    }
    catch
    {
        // ignore: some Office builds keep the data sheet hidden already
    }
}

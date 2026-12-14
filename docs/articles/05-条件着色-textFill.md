# 条件着色：为什么 `w:color` 改了，Word 里的字还是黑的

> 系列第 5 篇 · 技术细节 · 约 2800 字 · 含完整修复代码

![textFill 覆盖 color](images/fig-05-textfill.png)

*两份属性同时存在时，Word 用 fill 的颜色 —— 所以必须先删掉它*

「前三名标红、后三名标绿」——需求一句话，实现花了我两个下午。

第一次实现很直接：给 `Run.RunProperties` 加一个 `Color { Val = "FF0000" }`。跑完测试全绿，生成文档打开一看：**还是黑的**。

这篇文章讲清楚三件事：为什么颜色不生效、正确的写入方式、以及顺带会踩到的 run 拆散问题。

## 一、现象

需求是这样的：模板里有一行指标标签，希望按数值排名着色：

```
合格率   82.26%   ← 第一名，标红
合格率   78.05%   ← 最后一名，标绿
```

代码（第一版）：

```csharp
run.RunProperties ??= new RunProperties();
run.RunProperties.Elements<Color>().Remove();
run.RunProperties.Append(new Color { Val = "FF0000" });
```

单元测试断言 XML 里有 `w:color w:val="FF0000"` —— 通过。Word 打开 —— 黑色。

## 二、原因：`w14:textFill` 优先级更高

从 Word 2010 开始，文字颜色有了第二种表示法：`w14:textFill`（DrawingML 文字填充）。**当两者同时存在时，`w14:textFill` 胜出。**

而模板是人在 Word 里做的，Word 保存时经常给 run 带上：

```xml
<w:rPr>
  <w:color w:val="000000"/>
  <w14:textFill>
    <w14:solidFill>
      <w14:schemeClr w14:val="tx1"/>   <!-- 主题色「文字 1」，通常就是黑 -->
    </w14:solidFill>
  </w14:textFill>
</w:rPr>
```

你加了 `w:color=FF0000`，但只要 `textFill` 还在，Word 就用主题色渲染。**而且它比 `w:color` 更"权威"——即使用户在 Word 里手动改色，Word 也是优先改 fill。**

更麻烦的是：我从模板复制 run 时（表格循环里克隆模板行），**这份 `textFill` 是一起被复制过去的**。所以新插入的行天然带着"看不见的颜色覆盖"。

## 三、修复

三步，顺序不能反：

```csharp
public static void ApplyColor(Run run, string color)
{
    var props = run.RunProperties ?? (run.RunProperties = new RunProperties());

    // 1) 删掉所有 textFill（它优先于 w:color，留着就看不见新颜色）
    foreach (var fill in props.ChildElements
                 .Where(child => string.Equals(child.LocalName, "textFill", StringComparison.Ordinal))
                 .ToList())
        fill.Remove();

    // 2) 删掉旧的 w:color
    foreach (var old in props.Elements<Color>().ToList()) old.Remove();

    // 3) 按 schema 顺序插入新的 w:color
    var element = new Color { Val = color };
    var order = PropertyOrder.IndexOf("color");
    foreach (var child in props.ChildElements)
    {
        var index = PropertyOrder.IndexOf(child.LocalName);
        if (index > order)
        {
            props.InsertBefore(element, child);
            return;
        }
    }
    props.Append(element);
}
```

### 为什么第 3 步要这么麻烦？

因为 `RunProperties` 的子元素**在 OOXML schema 里是有顺序的**（`w:rFonts` → `w:b` → `w:i` → `w:color` → `w:sz` → …）。如果顺序错了，Word 不一定会报错，但可能直接忽略这个属性；某些情况下打开文档会提示"内容有问题，是否恢复"。

所以不能 `Append` 了事，要按 schema 顺序找插入点：

```csharp
private static readonly List<string> PropertyOrder = new()
{
    "rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike",
    "dstrike", "outline", "shadow", "emboss", "imprint", "noProof", "snapToGrid",
    "vanish", "webHidden", "color", "spacing", "w", "kern", "position", "sz",
    "szCs", "highlight", "u", "effect", "bdr", "shd", "fitText", "vertAlign",
    "rtl", "cs", "em", "lang", "eastAsianLayout", "specVanish", "oMath"
};
```

> 这份顺序表是从 ECMA-376 的 `CT_RPr` 定义抄的，只需要覆盖你实际会遇到的元素。

## 四、第二个坑：标签被拆成了很多个 run

修好颜色之后，出现了新问题：**同一个标签只有一半变红**，或者整个标签完全没变红。

原因：Word 在保存时会把一段文字拆成多个 `w:r`。你在编辑器里看起来是一句"合格率 82.26%"，XML 里可能是：

```xml
<w:r><w:t>合格</w:t></w:r>
<w:r><w:t>率 </w:t></w:r>
<w:r><w:t>82.26%</w:t></w:r>
```

拆散的原因很多：拼写检查标记、语言切换、输入法、修订痕迹，甚至只是 Word 心情好。

`{{m:合格率}}` 这种标签被拆到两个 run 里，就永远匹配不上。

### 解决：先按字符切分，再重组

思路是"把段落拉平成一串字符 + 每个字符的样式归属"，找到标签位置后，按需把 run 切开：

```csharp
// 伪代码：把 paragraph 里的 run 展开成字符流
foreach (var run in paragraph.Descendants<Run>())
{
    foreach (var text in run.Elements<Text>())
        buffer.AddRange(text.Text.Select(ch => new CharRef(ch, run)));
}
// 在 buffer 里匹配 {{...}}，然后把命中的字符段按 run 边界重新打包
```

我实现成了 `TagText.ReplaceColored(paragraph, tag, replacement, color)`：

- 匹配成功的字符段 → 用第一个 run 的样式克隆一个"外壳"（`CloneRunShell`），写入新文本和颜色；
- 未匹配的部分 → 原样保留，避免把用户的手动格式弄丢；
- 拆分点两侧的 run 各自保留自己的 `rPr`。

这一步做完，标签替换才算真的可靠。

## 五、排名和阈值怎么算

颜色只是"怎么画"，判断"哪个该红"是另一件事。我把它抽成了 `ColorSpec`：

```csharp
public sealed class ColorSpec
{
    public List<ThresholdRule> Thresholds { get; init; } = new(); // 大于 100 标红
    public List<RankRule> Ranks { get; init; } = new();           // 前三名标红、后三名标绿
    public string? Default { get; init; }

    public string? Resolve(double value, IReadOnlyList<double> series)
    {
        foreach (var rule in Thresholds)
            if (rule.Matches(value)) return rule.Color;

        foreach (var rule in Ranks)
            if (rule.Hit(value, series)) return rule.Color;   // 同类取最高优先

        return Default;
    }
}
```

两个细节：

1. **排名要在"整列"上算，不是逐行算**。所以渲染表格时要先收集该列所有值，再逐行着色；
2. **汇总行不参与排名**。否则合计值永远是第一名，标红毫无意义。

模板里也能直接写规则：

```
{{m:合格率|rank:3=red}}      ← 前三名标红
{{m:缺陷率|>5=red}}          ← 大于 5 标红
```

这样运营人员自己就能调，不用改代码。

## 六、验证

自动化测试只能断言 XML，所以我的验证分两层：

| 层 | 断言内容 |
| --- | --- |
| 单元测试 | `rPr` 里**没有** `textFill`；有 `w:color val="FF0000"`；`rPr` 子元素顺序符合 schema |
| 人工验收 | 生成文档用 Word 打开，肉眼确认颜色；用「显示格式」检查是否命中预期 run |

关键回归测试（没有它这个 bug 会复发）：

```csharp
[Fact]
public void Colour_survives_a_template_that_carries_textFill()
{
    var run = new Run(new Text("x"));
    run.RunProperties = new RunProperties(
        new Color { Val = "000000" },
        new TextFill(new SolidFill(new SchemeColor { Val = "tx1" })));

    ColorSpec.ApplyColor(run, "FF0000");

    Assert.Null(run.RunProperties!.ChildElements
        .FirstOrDefault(e => e.LocalName == "textFill"));
    Assert.Equal("FF0000", run.RunProperties.Elements<Color>().Single().Val!.Value);
}
```

## 七、一句话总结

> Word 的文字颜色有两个来源，`w14:textFill` 优先于 `w:color`；
> 从模板复制的 run 会带着它，所以**先删 textFill，再按 schema 顺序插 color**。

---

**上一篇**：Word 原生图表：改了数据为什么不生效
**下一篇**：大表怎么办：把筛选和聚合下推到数据库

**本系列**：选型 → 标签替换原理 → 表格循环 → 原生图表更新 → **条件着色** → 大表下推 → 快照对比 → 架构取舍

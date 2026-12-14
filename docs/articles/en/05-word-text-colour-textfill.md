# Why setting `w:color` does not change text colour in Word

> The `w14:textFill` trap — and the two afternoons it cost me

"Colour the top three rows red and the bottom three green" — one sentence of requirements, two afternoons of implementation.

My first attempt was obvious: add a `Color { Val = "FF0000" }` to the run properties. The test suite went green. I generated the document, opened it in Word — **still black**.

![w14:textFill overrides w:color](../images/fig-05-textfill-en.png)

## 1. Why the colour is ignored

Since Word 2010, text colour has a second representation: `w14:textFill` (DrawingML text fill). **When both exist, `w14:textFill` wins.**

Templates are authored in Word, and Word routinely stores runs like this:

```xml
<w:rPr>
  <w:color w:val="000000"/>
  <w14:textFill>
    <w14:solidFill>
      <w14:schemeClr w14:val="tx1"/>   <!-- theme colour "Text 1", usually black -->
    </w14:solidFill>
  </w14:textFill>
</w:rPr>
```

You add `w:color=FF0000`, but as long as `textFill` is present Word renders the theme colour. Worse: when you **clone a template row** for a table loop, that `textFill` is cloned too — so every generated row carries an invisible colour override.

## 2. The fix

Three steps, in this order:

```csharp
public static void ApplyColor(Run run, string color)
{
    var props = run.RunProperties ?? (run.RunProperties = new RunProperties());

    // 1) drop every textFill — it takes precedence over w:color
    foreach (var fill in props.ChildElements
                 .Where(child => string.Equals(child.LocalName, "textFill", StringComparison.Ordinal))
                 .ToList())
        fill.Remove();

    // 2) drop the old w:color
    foreach (var old in props.Elements<Color>().ToList()) old.Remove();

    // 3) insert the new w:color at its schema position
    var element = new Color { Val = color };
    var order = PropertyOrder.IndexOf("color");
    foreach (var child in props.ChildElements)
    {
        if (PropertyOrder.IndexOf(child.LocalName) > order)
        {
            props.InsertBefore(element, child);
            return;
        }
    }
    props.Append(element);
}
```

### Why step 3 cannot just append

The children of `w:rPr` have a **defined order** in the OOXML schema (`w:rFonts` → `w:b` → `w:i` → `w:color` → `w:sz` → …). If the order is wrong, Word may silently ignore the property, or it may greet the user with "unreadable content — recover?".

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

The list comes from the `CT_RPr` definition in ECMA-376; you only need the elements you actually meet.

## 3. Second trap: the tag is split across runs

Once colour worked, a new symptom appeared: **half of a tag turned red**, or none of it did.

Word splits a paragraph into multiple runs whenever there is any formatting difference — spell-check flags, language tags, input-method switching, revision marks, or simply because it feels like it. A tag like `{{m:pass-rate}}` may end up across two runs and never match.

The fix is to stop treating a paragraph as a string:

1. flatten the paragraph into a character stream plus a map of "which `w:t` owns which characters";
2. match tags on that stream;
3. map the match back to node boundaries and split the offending run(s).

A matched span becomes **three runs**: prefix, coloured value, suffix. The value run is a shallow clone of the original run (`CloneNode(false)`) with the original `RunProperties` deep-cloned into it, so it keeps the template's font while getting an independent colour.

## 4. Rank and threshold rules

Colouring is "how to paint"; deciding *which* value is red is a separate concern. I modelled it as a `ColorSpec`:

```csharp
public sealed class ColorSpec
{
    public List<ThresholdRule> Thresholds { get; init; } = new(); // > 5  => red
    public List<RankRule> Ranks { get; init; } = new();           // top 3 => red, bottom 3 => green

    public string? Resolve(double value, IReadOnlyList<double> series)
    {
        foreach (var rule in Thresholds)
            if (rule.Matches(value)) return rule.Color;

        foreach (var rule in Ranks)
            if (rule.Hit(value, series)) return rule.Color;

        return Default;
    }
}
```

Two details that matter:

1. **Ranking is computed over the whole column**, not row by row — so the renderer collects the column's values before painting any row;
2. **Summary rows are excluded from ranking**, otherwise the total is always "first place" and the colour is meaningless.

Template syntax keeps it configurable by the report author:

```
{{m:pass-rate|rank:3=red}}    top 3 red
{{m:defect-rate|>5=red}}      above 5 red
```

## 5. Verification

| Layer | Assertion |
| --- | --- |
| Unit test | `rPr` contains **no** `textFill`; contains `w:color val="FF0000"`; children follow schema order |
| Manual | Open in Word, check the colour, use "Reveal Formatting" to confirm which run was hit |

The regression test that keeps this from coming back:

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

## 6. One sentence

> Word stores text colour twice, and `w14:textFill` beats `w:color`.
> **Delete the fill first, then insert `w:color` at its schema position.**

---

*Part of a series on building a Word report engine in .NET: selection → tag replacement → table loops → native charts → **conditional colouring** → pushdown → snapshots → architecture trade-offs.*

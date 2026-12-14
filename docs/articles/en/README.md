# Building a Word report engine in .NET — English editions

Two of the eight posts are translated, chosen because they answer questions that have **no good answer online**, in any language.

| # | Post | The question it answers |
| --- | --- | --- |
| 4 | [A Word chart keeps two copies of its data](04-word-native-charts.md) | "I updated the chart but Word still shows the old numbers" |
| 5 | [Why setting `w:color` does not change text colour](05-word-text-colour-textfill.md) | "I set the run colour and Word renders black" |

The Chinese originals (plus the other six posts) live one level up in [`../`](../README.md).

## Publishing notes

- Both posts are self-contained: symptom → cause → fix → pitfalls → verification → one-sentence summary.
- Code excerpts come from a working implementation (`ReportStudio.Core/Docx`), so they compile with `DocumentFormat.OpenXml` + `ClosedXML`.
- Suggested targets: dev.to (primary), Medium (canonical → dev.to), Hacker News as a *Show/Ask* rather than a link drop.
- Keep the images: they explain the two-part data model and the two attribute layers faster than prose.

# Word 标签替换：`{{m:xxx}}` 明明在文档里，程序却找不到

> 系列第 2 篇 · 实现原理 · 约 3200 字 · 含完整代码

![一句话被拆成三个 run](images/fig-02-runs.png)

*编辑器里是一整行，XML 里是三个 run —— 匹配前必须先拼回去*

上一篇讲了选型。这篇开始讲实现，从最基础的一件小事开始：**把 `{{m:合格率}}` 换成 `82.26%`**。

听起来是一行 `string.Replace`，实际做下来要处理四个问题：标签被拆散、空格被吞掉、颜色要单独拆 run、替换后可能又拼出新标签。

## 一、现象

模板里写得好好的：

```
本次共检测 {{m:总台数}} 台，合格率 {{m:合格率|0.00%}}。
```

程序跑完，文档里还是原样。日志也没报错——因为没匹配到任何标签，"替换了 0 个"它自己觉得挺正常。

打开 XML 一看：

```xml
<w:p>
  <w:r><w:t>本次共检测 {{m:</w:t></w:r>
  <w:r><w:rPr><w:b/></w:rPr><w:t>总台数}}</w:t></w:r>
  <w:r><w:t> 台，合格率 </w:t></w:r>
  ...
</w:p>
```

`{{m:总台数}}` 被劈成了两个 run，中间还夹着一个加粗属性。

## 二、原因

OOXML 的段落不是"一个字符串"，而是一串 run：

```xml
<w:p>
  <w:r><w:rPr>…样式…</w:rPr><w:t>文字</w:t></w:r>
  <w:r>…</w:r>
</w:p>
```

**样式挂在 run 上，文字挂在 `w:t` 上**。Word 在保存时，只要一句话里存在任何格式差异（拼写检查波浪线、语言标记、输入法切换、修订痕迹、甚至光标位置），就会把它拆成多个 run。

所以**不能假设"一个段落 = 一段连续文本"**。任何 `paragraph.InnerText.Contains("{{")` 的判断都是不可靠的——`InnerText` 拼起来是对的，但节点是碎的。

## 三、解法：字符坐标模型

思路很朴素：**把段落拉平成"字符流 + 每个字符属于哪个 `w:t` 节点"，在字符流上做匹配，再映射回去。**

### 第 1 步：建立坐标

```csharp
var nodes = paragraph.Descendants<Text>().ToList();   // 所有 w:t
var full = string.Concat(nodes.Select(n => n.Text));  // 拼成完整文本
var matches = TagRegex.Matches(full);                 // 在完整文本上匹配
```

`TagRegex` 就是 `\{\{\s*([^{}]+?)\s*\}\}`，`{{` 和 `}}` 之间不允许再出现花括号，避免误吞。

### 第 2 步：把字符下标映射回节点

给定 `start`/`end` 两个字符位置，遍历节点、累加长度，找到覆盖它的节点与节点内偏移：

```csharp
private static (int StartIndex, int EndIndex, int StartOffset, int EndOffset)? Locate(
    List<Text> nodes, int start, int end)
{
    var startIndex = -1; var endIndex = -1;
    var cursor = 0; var startOffset = 0; var endOffset = 0;

    for (var i = 0; i < nodes.Count; i++)
    {
        var len = (nodes[i].Text ?? "").Length;
        if (startIndex < 0 && start < cursor + len) { startIndex = i; startOffset = start - cursor; }
        if (endIndex < 0 && end <= cursor + len)   { endIndex = i;   endOffset = end - cursor; }
        cursor += len;
    }
    ...
}
```

### 第 3 步：替换

分两种情况：

**同一个节点内**（常见）：直接切片拼接。

```csharp
nodes[i].Text = text[..startOffset] + replacement + text[endOffset..];
```

**跨多个节点**（就是前面那个坑）：

```csharp
nodes[start].Text = texts[start][..startOffset] + replacement;  // 前半段 + 新值
nodes[end].Text   = texts[end][endOffset..];                    // 后半段
for (var k = start + 1; k < end; k++) nodes[k].Text = "";       // 中间清空
```

注意是**清空而不是删除节点**——节点承载着样式，删掉会影响后续替换的坐标计算。

### 第 4 步：从后往前替换

如果一段里有三个标签，从前往后替换会让后面的下标全部漂移。所以倒序遍历：

```csharp
for (var i = matches.Count - 1; i >= 0; i--)
```

### 第 5 步：跑三遍

这一步很多人想不到，但必须做：

**替换之后，两段原本分离的文字可能拼成一个新标签。**

典型场景是表格循环：模板行里 `{{#t:明细}}` 被替换成空字符串后，它后面紧跟的 `{{t:明细.序号}}` 可能因为前面的删除而"露出"完整形式；或者用户把标签写在了两个段落里（虽然不推荐，但真实模板里出现过）。

所以外层套一个最多 3 次的循环，每轮重新采集节点、重新匹配，直到没有变化：

```csharp
for (var pass = 0; pass < 3; pass++)
{
    var nodes = paragraph.Descendants<Text>().ToList();
    var full = string.Concat(nodes.Select(n => n.Text));
    var matches = TagRegex.Matches(full);
    if (matches.Count == 0) break;
    ... // 替换
    if (!changed) break;
}
```

上限 3 次是为了防止"替换结果又产生同样的标签"导致死循环。

## 四、第二个坑：空格被吞掉

替换完发现 `本次共检测 186 台` 变成了 `本次共检测186 台`——少了一个空格。

原因：OOXML 对 `w:t` 的空白处理有规定。**首尾带空白的文本必须显式声明 `xml:space="preserve"`**，否则 Word 会按 XML 规范把首尾空格裁掉。

```csharp
private static void Preserve(Text node)
{
    var value = node.Text ?? "";
    node.Space = value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
        ? SpaceProcessingModeValues.Preserve
        : null;
}
```

**每次改写完 `Text` 都要重新判定**——因为原来的"中间片段"可能变成新的开头/结尾。

## 五、第三个坑：着色要把值单独拆成一个 run

需求是"合格率低于 80% 标红"。如果直接改整个 run 的颜色，附近的文字也会变红。

正确做法是把这个值切成**三段**：

```
[前缀 run]  [值 run（红色）]  [后缀 run]
```

```csharp
var valueRun = CloneRunShell(startRun, replacement);   // 复制样式，换成新文本
ColorSpec.ApplyColor(valueRun, color);                 // 只给这个 run 上色
startRun.InsertAfterSelf(valueRun);
```

`CloneRunShell` 的关键是"复制样式、不复制内容"：

```csharp
private static Run CloneRunShell(Run source, string text)
{
    var clone = (Run)source.CloneNode(false);                       // 浅拷贝 run 本身
    if (source.RunProperties is not null)
        clone.Append(source.RunProperties.CloneNode(true));         // 深拷贝样式
    var node = new Text(text);
    if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
        node.Space = SpaceProcessingModeValues.Preserve;
    clone.Append(node);
    return clone;
}
```

这样"值"继承了模板的字体字号，但颜色是独立的。相邻文字完全不受影响。

> 关于颜色为什么不能直接写 `w:color`，是下一篇的主题（`w14:textFill` 那个坑）。

**兜底**：如果 XML 结构出乎意料（比如 `w:t` 的父节点不是 `w:r`），`TryReplaceColored` 返回 `false`，退化成纯文本替换——宁可不着色，也不能崩。

## 六、单测怎么写

这类代码的测试不能只测"最终字符串对不对"，要测**节点结构**。我的用例覆盖：

| 场景 | 断言 |
| --- | --- |
| 标签在一个 run 里 | 文本正确，run 数量不变 |
| 标签拆成 3 个 run | 文本正确，且中间节点被清空 |
| 一段里两个标签 | 都能替换，互不影响 |
| 带空格的替换值 | `xml:space="preserve"` 已设置 |
| 着色 | 新增 run 有 `w:color`，相邻 run 没有 |
| 替换后拼出新标签 | 第二轮能命中 |

```csharp
[Fact]
public void Replaces_a_tag_split_across_runs()
{
    var p = new Paragraph(
        new Run(new Text("共 {{m:")),
        new Run(new Text("总数}} 台")));

    var count = TagText.Replace(p, tag => "186");

    Assert.Equal(1, count);
    Assert.Equal("共 186 台", TagText.Text(p));
}
```

## 七、一句话总结

> 段落不是字符串，是 run 的序列。
> **先拉平成字符流匹配，再按节点边界切分写回**，替换后记得重跑一遍。

---

**上一篇**：我给政企做 Word 报表自动化，为什么最后没用 docxtemplater
**下一篇**：Word 表格循环：克隆一行而不破坏样式

**本系列**：选型 → **标签替换原理** → 表格循环 → 原生图表更新 → 条件着色 → 大表下推 → 快照对比 → 架构取舍

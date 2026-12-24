/// A deliberately small, HTML-escaping Markdown renderer for AI answers. It supports headings,
/// paragraphs, lists, fenced code, pipe tables, inline code and **bold**. All model output is
/// HTML-escaped before any markup is added, so no raw HTML from the model reaches v-html.

function escapeHtml(value: string): string {
  return value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;')
}

function renderInline(value: string): string {
  return escapeHtml(value)
    .replace(/`([^`\n]+)`/g, '<code>$1</code>')
    .replace(/\*\*([^*\n]+)\*\*/g, '<strong>$1</strong>')
}

function splitTableRow(line: string): string[] {
  let text = line.trim()
  if (text.startsWith('|')) text = text.slice(1)
  if (text.endsWith('|')) text = text.slice(0, -1)
  return text.split('|').map((cell) => cell.trim())
}

function isTableSeparator(line: string): boolean {
  return /^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$/.test(line)
}

function isBlockStart(line: string): boolean {
  const trimmed = line.trim()
  return (
    trimmed.startsWith('```') ||
    trimmed.startsWith('|') ||
    /^#{1,6}\s+/.test(trimmed) ||
    /^\s*[-*+]\s+/.test(line) ||
    /^\s*\d+[.)]\s+/.test(line)
  )
}

export function renderMarkdown(source: string): string {
  const lines = (source || '').replace(/\r\n?/g, '\n').split('\n')
  let html = ''
  let i = 0
  while (i < lines.length) {
    const line = lines[i]
    const trimmed = line.trim()
    if (!trimmed) {
      i++
      continue
    }

    if (trimmed.startsWith('```')) {
      const code: string[] = []
      i++
      while (i < lines.length && !lines[i].trim().startsWith('```')) {
        code.push(lines[i])
        i++
      }
      if (i < lines.length) i++
      html += `<pre class="md-code"><code>${escapeHtml(code.join('\n'))}</code></pre>`
      continue
    }

    if (trimmed.startsWith('|') && i + 1 < lines.length && isTableSeparator(lines[i + 1])) {
      const header = splitTableRow(trimmed)
      i += 2
      const rows: string[][] = []
      while (i < lines.length && lines[i].trim().startsWith('|')) {
        rows.push(splitTableRow(lines[i]))
        i++
      }
      const thead = '<thead><tr>' + header.map((cell) => `<th>${renderInline(cell)}</th>`).join('') + '</tr></thead>'
      const tbody =
        '<tbody>' +
        rows
          .map(
            (row) =>
              '<tr>' + header.map((_, index) => `<td>${renderInline(row[index] ?? '')}</td>`).join('') + '</tr>',
          )
          .join('') +
        '</tbody>'
      html += `<div class="md-table-wrap"><table>${thead}${tbody}</table></div>`
      continue
    }

    const heading = /^(#{1,6})\s+(.*)$/.exec(trimmed)
    if (heading) {
      const level = Math.min(6, Math.max(1, heading[1].length))
      html += `<h${level}>${renderInline(heading[2])}</h${level}>`
      i++
      continue
    }

    const bullet = /^\s*[-*+]\s+(.*)$/.exec(line)
    const numbered = /^\s*\d+[.)]\s+(.*)$/.exec(line)
    if (bullet || numbered) {
      const ordered = !!numbered && !bullet
      const regex = ordered ? /^\s*\d+[.)]\s+(.*)$/ : /^\s*[-*+]\s+(.*)$/
      const items: string[] = []
      while (i < lines.length) {
        const match = regex.exec(lines[i])
        if (!match) break
        items.push(`<li>${renderInline(match[1])}</li>`)
        i++
      }
      html += ordered ? `<ol>${items.join('')}</ol>` : `<ul>${items.join('')}</ul>`
      continue
    }

    const paragraph: string[] = []
    while (i < lines.length) {
      const current = lines[i]
      if (!current.trim() || isBlockStart(current)) break
      paragraph.push(renderInline(current.trim()))
      i++
    }
    if (paragraph.length) {
      html += `<p>${paragraph.join('<br>')}</p>`
    } else {
      // Defensive: always consume a line so malformed input cannot loop forever.
      html += `<p>${renderInline(trimmed)}</p>`
      i++
    }
  }
  return html
}

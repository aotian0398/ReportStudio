import { describe, expect, it } from 'vitest'
import { createSseParser, parseSseText } from './sse'
import { formatDuration, formatSize, isTerminalStatus, runStatusLabel } from './format'

describe('SSE parser', () => {
  it('parses events split across chunks and ignores comments', () => {
    const messages: { event: string; data: string }[] = []
    const feed = createSseParser((message) => messages.push(message))
    feed(': connected\n\nevent: step\ndata: {"seq":1,"type":"step"}\n\n: ping\n\nevent: done\nda')
    expect(messages).toHaveLength(1)
    expect(messages[0]).toEqual({ event: 'step', data: '{"seq":1,"type":"step"}' })
    feed('ta: {"seq":2}\n\n')
    expect(messages).toHaveLength(2)
    expect(messages[1].event).toBe('done')
    expect(JSON.parse(messages[1].data).seq).toBe(2)
  })

  it('handles CRLF line endings and multi-line data', () => {
    const messages = parseSseText('event: reply\r\ndata: line1\r\ndata: line2\r\n\r\n')
    expect(messages).toEqual([{ event: 'reply', data: 'line1\nline2' }])
  })

  it('ignores trailing incomplete blocks', () => {
    expect(parseSseText('event: step\ndata: partial')).toEqual([])
  })
})

describe('format helpers', () => {
  it('formats durations and sizes', () => {
    expect(formatDuration(0)).toBe('0 秒')
    expect(formatDuration(450)).toBe('450 毫秒')
    expect(formatDuration(2400)).toBe('2.4 秒')
    expect(formatDuration(125000)).toBe('2 分 5 秒')
    expect(formatSize(512)).toBe('512 B')
    expect(formatSize(2048)).toBe('2.0 KB')
  })

  it('classifies terminal statuses', () => {
    expect(isTerminalStatus('succeeded')).toBe(true)
    expect(isTerminalStatus('failed')).toBe(true)
    expect(isTerminalStatus('awaiting_confirmation')).toBe(false)
    expect(runStatusLabel('awaiting_confirmation')).toBe('等待确认计划')
  })
})

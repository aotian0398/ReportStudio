export interface SseMessage {
  event: string
  data: string
}

/**
 * Incremental Server-Sent Events parser. Feed decoded text chunks; complete event blocks
 * (terminated by a blank line) are delivered to onMessage. Comment lines (": ping") are ignored.
 */
export function createSseParser(onMessage: (message: SseMessage) => void): (chunk: string) => void {
  let buffer = ''
  return (chunk: string) => {
    buffer = (buffer + chunk).replace(/\r\n/g, '\n')
    let boundary = buffer.indexOf('\n\n')
    while (boundary >= 0) {
      const block = buffer.slice(0, boundary)
      buffer = buffer.slice(boundary + 2)
      boundary = buffer.indexOf('\n\n')
      let event = 'message'
      const dataLines: string[] = []
      for (const line of block.split('\n')) {
        if (line.length === 0 || line.startsWith(':')) continue
        if (line.startsWith('event:')) event = line.slice(6).trim()
        else if (line.startsWith('data:')) dataLines.push(line.slice(5).replace(/^ /, ''))
      }
      if (dataLines.length > 0) onMessage({ event, data: dataLines.join('\n') })
    }
  }
}

/** Parses a complete SSE reply (used by tests and simple non-streaming consumers). */
export function parseSseText(text: string): SseMessage[] {
  const messages: SseMessage[] = []
  createSseParser((message) => messages.push(message))(text)
  return messages
}

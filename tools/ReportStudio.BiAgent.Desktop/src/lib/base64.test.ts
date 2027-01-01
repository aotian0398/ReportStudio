import { describe, expect, it } from 'vitest'
import { blobToBase64, bytesToBase64 } from './base64'

describe('report blob base64', () => {
  it('encodes short and multi-chunk byte arrays', () => {
    expect(bytesToBase64(new Uint8Array([]))).toBe('')
    expect(bytesToBase64(new TextEncoder().encode('ReportStudio'))).toBe(btoa('ReportStudio'))

    const large = new Uint8Array(70_000)
    for (let index = 0; index < large.length; index++) large[index] = index % 251
    const encoded = bytesToBase64(large)
    expect(encoded).toBe(Buffer.from(large).toString('base64'))
    expect(encoded.length).toBe(Math.ceil(large.length / 3) * 4)
  })

  it('encodes a Blob payload (downloaded report) for the Rust temp-file command', async () => {
    const blob = new Blob(['<html>报告</html>'], { type: 'text/html' })
    const expected = Buffer.from(await blob.arrayBuffer()).toString('base64')
    expect(await blobToBase64(blob)).toBe(expected)
  })
})

import { describe, expect, it } from 'vitest'
import { fileExtension, fileNameOnly, formatBytes, formatDateTime, metricDisplayText } from './format'

describe('format helpers', () => {
  it('formats byte counts', () => {
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(2048)).toBe('2.0 KB')
    expect(formatBytes(5 * 1024 * 1024)).toBe('5.00 MB')
    expect(formatBytes(null)).toBe('—')
    expect(formatBytes(Number.NaN)).toBe('—')
  })

  it('extracts file names and extensions across separators', () => {
    expect(fileNameOnly('samples/巡检明细.xlsx')).toBe('巡检明细.xlsx')
    expect(fileNameOnly('C:\\data\\sales.xlsm')).toBe('sales.xlsm')
    expect(fileNameOnly('')).toBe('—')
    expect(fileExtension('report.final.XLSX')).toBe('XLSX')
    expect(fileExtension('noext')).toBe('')
  })

  it('passes through unknown date strings and formats real ones', () => {
    expect(formatDateTime(null)).toBe('—')
    expect(formatDateTime('not-a-date')).toBe('not-a-date')
    expect(formatDateTime('2026-03-01T08:05:00')).toMatch(/^2026-03-01 \d{2}:05$/)
  })

  it('localizes the category count produced by the evaluator', () => {
    expect(metricDisplayText('3 个分类')).toBe('3 个分类')
    expect(metricDisplayText('合计')).toBe('合计')
    expect(metricDisplayText('', 4)).toBe('4 个分类')
  })
})

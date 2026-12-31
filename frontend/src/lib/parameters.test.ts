import { describe, expect, it } from 'vitest'
import {
  ALL_VALUE,
  dateParamInputValue,
  enumDefaultValue,
  normalizeAllSelection,
  normalizeDateParamInput,
  withAllOption,
} from './parameters'

describe('enum parameter helpers', () => {
  it('always offers 全部 first and drops blanks / duplicates', () => {
    expect(withAllOption(['华东', '', null, '华东', ' 华南 '])).toEqual([ALL_VALUE, '华东', '华南'])
    expect(withAllOption([])).toEqual([ALL_VALUE])
  })

  it('collapses a mixed multi-select into either 全部 or the picked values', () => {
    expect(normalizeAllSelection([ALL_VALUE, '华东'], ['华东'])).toEqual([ALL_VALUE])
    expect(normalizeAllSelection([ALL_VALUE, '华东'], [ALL_VALUE])).toEqual(['华东'])
    expect(normalizeAllSelection([], ['华东'])).toEqual([ALL_VALUE])
    expect(normalizeAllSelection(['华东'], [ALL_VALUE])).toEqual(['华东'])
  })

  it('falls back to 全部 when no default is saved', () => {
    expect(enumDefaultValue('')).toBe(ALL_VALUE)
    expect(enumDefaultValue(null)).toBe(ALL_VALUE)
    expect(enumDefaultValue('华东')).toBe('华东')
  })
})

describe('date parameter helpers', () => {
  it('formats values for date and datetime-local inputs', () => {
    expect(dateParamInputValue('2026-03-01')).toBe('2026-03-01')
    expect(dateParamInputValue('2026-03-01 08:30')).toBe('2026-03-01T08:30')
  })

  it('normalizes datetime-local values back to API text', () => {
    expect(normalizeDateParamInput('2026-03-01T08:30')).toBe('2026-03-01 08:30:00')
    expect(normalizeDateParamInput('2026-03-01T08:30:15')).toBe('2026-03-01 08:30:15')
    expect(normalizeDateParamInput(' 2026-03-01 ')).toBe('2026-03-01')
  })
})

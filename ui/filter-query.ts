import {searchMatcher} from './command-search'

export type FilterableItem = {
  name: string
  bytes: number
  kind?: string
  date?: string
}

export type ParsedQuery = {
  globs: RegExp[]
  exts: string[]
  types: string[]
  minBytes: number | null
  maxBytes: number | null
  minAgeDays: number | null
  maxAgeDays: number | null
  excludes: string[]
  textTerms: string[]
  hasStructured: boolean
}

const SIZE_UNITS: Record<string, number> = {
  b: 1,
  k: 1024, kb: 1000, kib: 1024,
  m: 1024 ** 2, mb: 1_000_000, mib: 1024 ** 2,
  g: 1024 ** 3, gb: 1_000_000_000, gib: 1024 ** 3,
  t: 1024 ** 4, tb: 1_000_000_000_000, tib: 1024 ** 4,
}

const AGE_UNITS: Record<string, number> = {
  d: 1, w: 7, m: 30, y: 365,
}

function globToRegex(pattern: string): RegExp {
  const escaped = pattern.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.')
  return new RegExp('^' + escaped + '$', 'i')
}

export function parseFilterQuery(raw: string): ParsedQuery {
  const out: ParsedQuery = {
    globs: [],
    exts: [],
    types: [],
    minBytes: null,
    maxBytes: null,
    minAgeDays: null,
    maxAgeDays: null,
    excludes: [],
    textTerms: [],
    hasStructured: false,
  }
  const trimmed = raw.trim()
  if (!trimmed) return out

  const tokens = trimmed.split(/\s+/).filter(Boolean)
  for (const tok of tokens) {
    const low = tok.toLowerCase()

    // Size predicate: >10gb, >=500mb, <100kb, <=1gib
    const sizeMatch = /^(>=|<=|>|<)(\d+(?:\.\d+)?)(b|kib|kb|k|mib|mb|m|gib|gb|g|tib|tb|t)$/.exec(low)
    if (sizeMatch) {
      const op = sizeMatch[1]
      const val = Math.round(parseFloat(sizeMatch[2]) * SIZE_UNITS[sizeMatch[3]])
      if (Number.isFinite(val) && val >= 0) {
        if (op === '>' || op === '>=') out.minBytes = Math.max(out.minBytes ?? 0, op === '>' ? val + 1 : val)
        else out.maxBytes = out.maxBytes === null ? (op === '<' ? Math.max(0, val - 1) : val) : Math.min(out.maxBytes, op === '<' ? Math.max(0, val - 1) : val)
        out.hasStructured = true
        continue
      }
    }

    // Age predicate: >90d, >=1y, <30d, <=2w
    const ageMatch = /^(>=|<=|>|<)(\d+(?:\.\d+)?)(d|w|m|y)$/.exec(low)
    if (ageMatch) {
      const op = ageMatch[1]
      const days = parseFloat(ageMatch[2]) * AGE_UNITS[ageMatch[3]]
      if (Number.isFinite(days) && days >= 0) {
        if (op === '>' || op === '>=') out.minAgeDays = Math.max(out.minAgeDays ?? 0, days)
        else out.maxAgeDays = out.maxAgeDays === null ? days : Math.min(out.maxAgeDays, days)
        out.hasStructured = true
        continue
      }
    }

    // Type predicate: type:video, kind:archive
    const typeMatch = /^(?:type|kind):([a-z0-9_-]+)$/.exec(low)
    if (typeMatch) {
      out.types.push(typeMatch[1])
      out.hasStructured = true
      continue
    }

    // Extension predicate: ext:vhdx, ext:.vhdx, *.vhdx
    const extMatch = /^ext:\.?([a-z0-9_+-]{1,16})$/.exec(low)
    if (extMatch) {
      out.exts.push('.' + extMatch[1])
      out.hasStructured = true
      continue
    }

    // Exclusion term: -node_modules
    if (low.startsWith('-') && low.length > 1) {
      out.excludes.push(low.slice(1))
      out.hasStructured = true
      continue
    }

    // Glob pattern: *.vhdx, *backup*, img_??.png
    if (low.includes('*') || low.includes('?')) {
      out.globs.push(globToRegex(low))
      out.hasStructured = true
      continue
    }

    out.textTerms.push(tok)
  }
  return out
}

export function buildFilterMatcher(raw: string, nowMs = Date.now()): (item: FilterableItem, displayTitle?: string) => boolean {
  const parsed = parseFilterQuery(raw)
  const textMatch = parsed.textTerms.length ? searchMatcher(parsed.textTerms.join(' ')) : null

  return (item: FilterableItem, displayTitle?: string) => {
    const label = displayTitle ?? item.name
    const lowLabel = label.toLowerCase()
    const baseName = lowLabel.split(/[\\/]/).pop() ?? lowLabel

    if (parsed.minBytes !== null && item.bytes < parsed.minBytes) return false
    if (parsed.maxBytes !== null && item.bytes > parsed.maxBytes) return false

    if (parsed.minAgeDays !== null || parsed.maxAgeDays !== null) {
      const ts = item.date ? Date.parse(item.date) : NaN
      if (!Number.isFinite(ts)) return false
      const ageDays = (nowMs - ts) / 86_400_000
      if (parsed.minAgeDays !== null && ageDays < parsed.minAgeDays) return false
      if (parsed.maxAgeDays !== null && ageDays > parsed.maxAgeDays) return false
    }

    if (parsed.types.length && (!item.kind || !parsed.types.includes(item.kind.toLowerCase()))) return false
    if (parsed.exts.length && !parsed.exts.some(ext => baseName.endsWith(ext))) return false
    if (parsed.globs.length && !parsed.globs.every(rx => rx.test(baseName) || rx.test(lowLabel))) return false
    if (parsed.excludes.length && parsed.excludes.some(ex => lowLabel.includes(ex))) return false
    if (textMatch && !textMatch(label)) return false
    return true
  }
}

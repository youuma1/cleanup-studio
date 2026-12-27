export type SunburstInput = {
 code?: string
 id: string
 name: string
 bytes: number
 delta?: number | null
}

export type SunburstSlice = {
 item: SunburstInput
 start: number
 end: number
 frac: number
 bucket: boolean
 colorIndex: number
}

export function buildSunburstSlices(
 items: readonly SunburstInput[],
 total: number,
 otherLabel: string,
 maxVisible = 8
): { slices: SunburstSlice[]; denominator: number } {
 const positive = items.filter(i => i.bytes > 0).sort((a, b) => b.bytes - a.bytes)
 if (!positive.length) return { slices: [], denominator: 0 }
 const itemSum = positive.reduce((s, i) => s + i.bytes, 0)
 const denominator = Math.max(total > 0 ? total : 0, itemSum)
 const limit = Math.max(1, maxVisible)
 const head = positive.length > limit ? positive.slice(0, limit - 1) : positive
 const tailBytes = positive.length > limit ? positive.slice(limit - 1).reduce((s, i) => s + i.bytes, 0) : 0
 const residual = Math.max(0, denominator - itemSum)
 const merged: SunburstInput[] = [...head]
 const extraOther = tailBytes + residual
 if (extraOther > 0) {
  const existing = merged.findIndex(x => x.id === 'other')
  if (existing >= 0) {
   merged[existing] = { ...merged[existing], bytes: merged[existing].bytes + extraOther }
  } else {
   merged.push({ id: 'other', name: otherLabel, bytes: extraOther })
  }
 }
 const tau = Math.PI * 2
 let angle = -Math.PI / 2
 const slices: SunburstSlice[] = merged.map((item, i) => {
  const frac = item.bytes / denominator
  const start = angle
  const end = i === merged.length - 1 ? (-Math.PI / 2 + tau) : (angle + frac * tau)
  angle = end
  const bucket = item.id === 'other' || item.id === 'self'
  return { item, start, end, frac, bucket, colorIndex: i }
 })
 return { slices, denominator }
}

export function sunburstArcPath(
 cx: number,
 cy: number,
 r1: number,
 r2: number,
 a0: number,
 a1: number,
 single: boolean
): string {
 const span = a1 - a0
 if (single || span >= Math.PI * 2 - 0.001) {
  return `M${cx} ${cy - r2}A${r2} ${r2} 0 1 1 ${cx} ${cy + r2}A${r2} ${r2} 0 1 1 ${cx} ${cy - r2}ZM${cx} ${cy - r1}A${r1} ${r1} 0 1 0 ${cx} ${cy + r1}A${r1} ${r1} 0 1 0 ${cx} ${cy - r1}Z`
 }
 const gap = Math.min(0.012, span * 0.25)
 const s = a0 + gap / 2
 const e = a1 - gap / 2
 const large = e - s > Math.PI ? 1 : 0
 const x0 = cx + r2 * Math.cos(s), y0 = cy + r2 * Math.sin(s)
 const x1 = cx + r2 * Math.cos(e), y1 = cy + r2 * Math.sin(e)
 const x2 = cx + r1 * Math.cos(e), y2 = cy + r1 * Math.sin(e)
 const x3 = cx + r1 * Math.cos(s), y3 = cy + r1 * Math.sin(s)
 return `M${x0.toFixed(1)} ${y0.toFixed(1)}A${r2} ${r2} 0 ${large} 1 ${x1.toFixed(1)} ${y1.toFixed(1)}L${x2.toFixed(1)} ${y2.toFixed(1)}A${r1} ${r1} 0 ${large} 0 ${x3.toFixed(1)} ${y3.toFixed(1)}Z`
}

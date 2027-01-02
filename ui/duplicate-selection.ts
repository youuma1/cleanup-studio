export type DuplicateRow = {
 id: string
 name: string
 bytes: number
 keep: boolean
 blocked: boolean
 lastWriteUtc?: string | null
 hasDate?: boolean
 links?: number
 hardLinked?: boolean
 ext?: string | null
 dimensions?: string | null
}

export type DuplicateGroup = {
 hash: string
 rows: DuplicateRow[]
}

export type DuplicateStrategy = 'shortest' | 'newest' | 'oldest' | 'folder'

function folderKey(path:string){
 return path.trim().replaceAll('/','\\').replace(/\\+$/g,'').toLowerCase()
}

export function parseDuplicateTimestamp(row: Pick<DuplicateRow, 'lastWriteUtc' | 'hasDate'>): number | null {
 if (row.hasDate === false || typeof row.lastWriteUtc !== 'string' || !row.lastWriteUtc.trim()) return null
 const ms = Date.parse(row.lastWriteUtc)
 return Number.isFinite(ms) ? ms : null
}

function comparePaths(a: DuplicateRow, b: DuplicateRow): number {
 const lowerA = a.name.toLowerCase()
 const lowerB = b.name.toLowerCase()
 if (lowerA !== lowerB) return lowerA < lowerB ? -1 : 1
 return a.name < b.name ? -1 : a.name > b.name ? 1 : 0
}

export function canAutoPickByDate(groups: readonly DuplicateGroup[] | undefined): boolean {
 if (!groups?.length) return false
 const eligible = groups.filter(g => !g.rows.some(r => r.blocked) && g.rows.length >= 2)
 if (!eligible.length) return false
 return eligible.every(g => g.rows.every(r => parseDuplicateTimestamp(r) !== null))
}

export function chooseDuplicateKeeper(rows: readonly DuplicateRow[], strategy: DuplicateStrategy, folder=''): DuplicateRow | null {
 if (rows.length < 2 || rows.some(r => r.blocked||r.hardLinked||(r.links??1)>1)) return null
 if(strategy==='folder'){
  const key=folderKey(folder)
  if(!/^[a-z]:\\/.test(key)&&!/^[a-z]:$/.test(key))return null
  const matches=rows.filter(row=>folderKey(row.name).startsWith(key+'\\'))
  return matches.sort((a,b)=>a.name.length-b.name.length||comparePaths(a,b))[0]??null
 }
 if (strategy === 'shortest') {
  return [...rows].sort((a, b) => (a.name.length - b.name.length) || comparePaths(a, b))[0]
 }
 const stamped = rows.map(row => ({ row, ms: parseDuplicateTimestamp(row) }))
 if (stamped.some(item => item.ms === null)) return null
 stamped.sort((a, b) => {
  const diff = strategy === 'newest' ? (b.ms! - a.ms!) : (a.ms! - b.ms!)
  return diff !== 0 ? diff : comparePaths(a.row, b.row)
 })
 return stamped[0].row
}

export function selectDuplicatesByStrategy(
 groups: readonly DuplicateGroup[] | undefined,
 strategy: DuplicateStrategy,
 folder=''
): { ids: string[]; keepers: Map<string, string>; incompleteDates: boolean } {
 const ids: string[] = []
 const keepers = new Map<string, string>()
 if (!groups?.length) return { ids, keepers, incompleteDates: false }
 let incompleteDates = false
 for (const g of groups) {
  if (g.rows.some(r => r.blocked) || g.rows.length < 2) continue
  const keeper = chooseDuplicateKeeper(g.rows, strategy,folder)
  if (!keeper) {
   if (strategy === 'newest' || strategy === 'oldest') incompleteDates = true
   continue
  }
  keepers.set(g.hash, keeper.id)
  for (const r of g.rows) {
   if (r.id !== keeper.id && !r.blocked) ids.push(r.id)
  }
 }
 return { ids, keepers, incompleteDates }
}

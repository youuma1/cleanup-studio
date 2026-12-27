function foldText(text: string) {
 if (!/[^\x00-\x7f]/.test(text)) return text.toLowerCase()
 return text.normalize('NFKC').toLowerCase().normalize('NFD')
  .replace(/(\p{Script=Latin})\p{M}+/gu, '$1').normalize('NFC')
}

export function normalizeSearch(text: string) {
 return foldText(text).replace(/[\s/_·\p{Pd}]+/gu, ' ').trim()
}

export function searchMatcher(query: string) {
 const term = foldText(query).trim()
 const words = term ? term.split(/\s+/) : []
 return (haystack: string) => {
  if (!words.length) return true
  const target = foldText(haystack)
  return words.every(word => target.includes(word))
 }
}

export function searchCommands(names: Record<string, string>, query: string) {
 const entries = Object.entries(names).map(([id, name]) => ({id, name}))
 const term = normalizeSearch(query)
 if (!term) return entries
 const words = term.split(' ')
 return entries.map(command => {
  const label = normalizeSearch(command.name)
  const id = normalizeSearch(command.id)
  const searchable = (label + ' ' + id).split(' ')
  let score = Infinity
  if (label === term || id === term) score = 0
  else if (label.startsWith(term)) score = 1
  else if (label.includes(term) || id.includes(term)) score = 2
  else if (words.every(word => searchable.some(part => part.startsWith(word)))) score = 3
  else if (words.length === 1 && term.length >= 2)
   score = 4 + Math.min(gaps(label, term), gaps(id, term))
  return {command, score}
 }).filter(match => Number.isFinite(match.score))
  .sort((a, b) => a.score - b.score).map(match => match.command)
}

function gaps(text: string, term: string) {
 let position = -1
 let skipped = 0
 for (const character of term) {
  const next = text.indexOf(character, position + 1)
  if (next < 0) return Infinity
  skipped += next - position - 1
  position = next
 }
 return skipped
}

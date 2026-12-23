// Keep Tab focus inside modal <dialog> elements (including single-button dialogs)
// and restore focus to the triggering element when the dialog closes.
const FOCUSABLE = 'button:not(:disabled), [href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])'

export function confirmationKeys(dialog: HTMLDialogElement) {
 let opener: HTMLElement | null = null
 function trackFocus(event: FocusEvent) {
  if (!dialog.open && event.target instanceof HTMLElement && !dialog.contains(event.target)) {
   opener = event.target
  }
 }
 function cycle(event: KeyboardEvent) {
  if (event.key !== 'Tab') return
  const actions = dialog.querySelectorAll<HTMLElement>(FOCUSABLE)
  if (!actions.length) return
  const first = actions[0], last = actions[actions.length - 1]
  if (actions.length === 1 || document.activeElement === (event.shiftKey ? first : last) || !dialog.contains(document.activeElement)) {
   event.preventDefault()
   ;(event.shiftKey ? last : first).focus()
  }
 }
 function onClose() {
  const target = opener
  opener = null
  if (target && target.isConnected) target.focus()
 }
 document.addEventListener('focusin', trackFocus)
 dialog.addEventListener('keydown', cycle)
 dialog.addEventListener('close', onClose)
 return {
  destroy: () => {
   document.removeEventListener('focusin', trackFocus)
   dialog.removeEventListener('keydown', cycle)
   dialog.removeEventListener('close', onClose)
  }
 }
}

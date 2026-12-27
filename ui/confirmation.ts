// Keep Tab focus inside modal <dialog> elements (including single-button dialogs)
// and restore focus to the triggering element when the dialog closes.
const FOCUSABLE = 'button:not(:disabled), [href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])'

export function confirmationKeys(dialog: HTMLDialogElement) {
 let opener = document.activeElement instanceof HTMLElement ? document.activeElement : null
 function trackFocus(event: FocusEvent) {
  if (!dialog.open && event.target instanceof HTMLElement && !dialog.contains(event.target)) {
   opener = event.target
  }
 }
 function cycle(event: KeyboardEvent) {
  if (event.key !== 'Tab') return
  const actions = Array.from(dialog.querySelectorAll<HTMLElement>(FOCUSABLE))
   .filter(el => el.tabIndex >= 0 && !el.closest('[inert]') && el.getClientRects().length && getComputedStyle(el).visibility === 'visible')
  if (!actions.length) return
  const first = actions[0], last = actions[actions.length - 1]
  if (actions.length === 1 || document.activeElement === (event.shiftKey ? first : last) || !actions.some(el => el === document.activeElement)) {
   event.preventDefault()
   ;(event.shiftKey ? last : first).focus()
  }
 }
 function onClose() {
  // A queued close event can arrive after a quick keyboard reopen.
  if (dialog.open) return
  const target = opener
  opener = null
  if (target && target.isConnected) target.focus()
 }
 document.addEventListener('focusin', trackFocus)
 dialog.addEventListener('keydown', cycle)
 dialog.addEventListener('close', onClose)
 return () => {
  document.removeEventListener('focusin', trackFocus)
  dialog.removeEventListener('keydown', cycle)
  dialog.removeEventListener('close', onClose)
 }
}

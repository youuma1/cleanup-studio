// Both confirmation dialogs contain only action buttons. Keep Tab inside
// WebView2 even when the browser would move focus to its own chrome.
export function confirmationKeys(dialog: HTMLDialogElement) {
 function cycle(event: KeyboardEvent) {
  if (event.key !== 'Tab') return
  const actions = dialog.querySelectorAll<HTMLButtonElement>('button:enabled')
  const first = actions[0], last = actions[actions.length - 1]
  if (first && document.activeElement === (event.shiftKey ? first : last)) {
   event.preventDefault()
   ;(event.shiftKey ? last : first).focus()
  }
 }
 dialog.addEventListener('keydown', cycle)
 return {destroy: () => dialog.removeEventListener('keydown', cycle)}
}

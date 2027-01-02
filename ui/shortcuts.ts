export const shortcuts = [
 ['palette','Ctrl+K','Command palette','KeyK'],
 ['find','Ctrl+F','Find','KeyF'],
 ['sidebar','Ctrl+B','Sidebar','KeyB'],
 ['refresh','F5','Refresh','F5'],
 ['back','Alt+←','Back','ArrowLeft'],
 ['forward','Alt+→','Forward','ArrowRight'],
 ['help','?','Shortcuts','Slash'],
 ['close','Esc','Close','Escape']
] as const

export function shortcut(e:KeyboardEvent){
 if(e.defaultPrevented||e.metaKey||e.isComposing)return
 const editable=typeof HTMLElement!=='undefined'&&e.target instanceof HTMLElement&&
   (e.target.isContentEditable||!!e.target.closest('input,textarea,select,[role=textbox]'))
 if(!editable&&!e.ctrlKey&&!e.altKey&&e.key==='/')return 'find'
 const hit=shortcuts.find(([action,keys,,code])=>
  e.ctrlKey===keys.startsWith('Ctrl+')&&e.altKey===keys.startsWith('Alt+')&&
  (action==='help'?e.key==='?'||e.shiftKey&&e.code===code:!e.shiftKey&&e.code===code)
 )?.[0]
 if(editable&&hit!=='palette'&&hit!=='find'&&hit!=='sidebar'&&hit!=='refresh')return
 return hit
}

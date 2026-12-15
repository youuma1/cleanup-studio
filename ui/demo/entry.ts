import '../main'
import './demo.css'
import {events} from './rpc'

document.querySelector('#system')!.addEventListener('click',()=>{
 if (!document.querySelector('nav button:disabled'))
   events.dispatchEvent(new CustomEvent('shortcut',{detail:'storage'}))
})
// Never inspect dropped files, even when the desktop UI has a drop target.
window.addEventListener('drop',e=>{e.preventDefault();e.stopImmediatePropagation()},true)
document.addEventListener('click',e=>{
 if ((e.target as Element).closest('nav button,.vault,#system')) window.scrollTo(0,0)
},true)
document.querySelector('#menu')!.addEventListener('click',()=>document.querySelector<HTMLButtonElement>('.collapse')?.click())
document.addEventListener('click',e=>{
 if(innerWidth<=760&&(e.target as Element).closest('nav button,.vault,#system,header>button,section'))
   document.querySelector<HTMLButtonElement>('header:not(.compact) .collapse')?.click()
})

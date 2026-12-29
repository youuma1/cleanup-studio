import '../main'
import './demo.css'
import {events} from './rpc'

const examples = new Map([
 ['#smart-scan','scan'],
 ['#disk-x-ray','xray'],
 ['#ai-radar','ai'],
 ['#windows-tweaks','tweaks'],
 ['#updates','winget']
])
let canNavigate=false
let currentView='home'
let pendingExample:string|undefined=examples.get(window.location.hash)
function openExample(){
 if(!canNavigate||pendingExample===undefined)return
 const example=pendingExample
 pendingExample=undefined
 events.dispatchEvent(new CustomEvent('shortcut',{detail:example}))
}
events.addEventListener('demo-navigation',e=>{
 const {idle,view}=(e as CustomEvent<{idle:boolean,view:string}>).detail
 canNavigate=idle
 currentView=view
 openExample()
})
window.addEventListener('hashchange',()=>{
 pendingExample=examples.get(window.location.hash)??'home'
 openExample()
})

const shareDialog=document.querySelector<HTMLDialogElement>('#share-demo')!
const shareLink=document.querySelector<HTMLInputElement>('#demo-link')!
const shareStatus=document.querySelector<HTMLElement>('#demo-link-status')!
document.querySelector('#share-example')!.addEventListener('click',()=>{
 const command=currentView==='disk'?'xray':currentView
 const fragment=[...examples].find(([,id])=>id===command)?.[0]??''
 shareLink.value='https://youuma1.github.io/cleanup-studio/demo/'+fragment
 shareStatus.textContent=''
 shareDialog.showModal()
 shareLink.select()
})
document.querySelector('#copy-demo-link')!.addEventListener('click',async()=>{
 try{
   await navigator.clipboard.writeText(shareLink.value)
   shareStatus.textContent='Link copied.'
 }catch{
   shareLink.select()
   shareStatus.textContent='Copy the selected link manually.'
 }
})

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

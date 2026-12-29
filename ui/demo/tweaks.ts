import {tweakIds} from '../labels'

type Spec={id:string,category:string,refresh:string,scope?:'Hkcu'|'ReadOnlyDiagnostic',privacy?:boolean,
 diff:{path:string,kind:'REG_DWORD'|'REG_SZ',now:string,next:string}[]}
const adv='Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced'
const exp='Software\\Microsoft\\Windows\\CurrentVersion\\Explorer'
const pol='Software\\Policies\\Microsoft\\Windows\\'
const cdm='Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager'
const d=(key:string,name:string,now:string,next:string)=>({path:'HKCU\\'+key+'\\'+name,kind:'REG_DWORD' as const,now,next})
const s=(key:string,name:string,now:string,next:string)=>({path:'HKCU\\'+key+'\\'+name,kind:'REG_SZ' as const,now,next})
const specs:Spec[]=[
 {id:'extensions',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'HideFileExt','1','0')]},
 {id:'hidden',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'Hidden','2','1')]},
 {id:'explorer.launchToPc',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'LaunchTo','0','1')]},
 {id:'explorer.searchHistory',category:'Explorer',refresh:'SignOut',diff:[d(pol+'Explorer','DisableSearchBoxSuggestions','missingKey','1')]},
 {id:'explorer.classicMenu',category:'Explorer',refresh:'ExplorerRefresh',diff:[s('Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32','(Default)','missingKey','""')]},
 {id:'explorer.compactMode',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'UseCompactMode','missingValue','1')]},
 {id:'explorer.fullPath',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(exp+'\\CabinetState','FullPath','missingValue','1')]},
 {id:'explorer.noSyncAds',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'ShowSyncProviderNotifications','1','0')]},
 {id:'explorer.noRecentFiles',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(exp,'ShowRecent','1','0'),d(exp,'ShowFrequent','1','0')]},
 {id:'explorer.showEmptyDrives',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'HideDrivesWithNoMedia','1','0')]},
 {id:'explorer.noClipchampMenu',category:'Explorer',refresh:'ExplorerRefresh',diff:[s('Software\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Blocked','{8AB635EC-1C17-494E-A575-0550187E7485}','missingKey','""')]},
 {id:'explorer.statusBar',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'ShowStatusBar','0','1')]},
 {id:'explorer.noCheckBoxes',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'AutoCheckSelect','1','0')]},
 {id:'explorer.separateProcess',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'SeparateProcess','0','1')]},
 {id:'explorer.noSharingWizard',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'SharingWizardOn','1','0')]},
 {id:'explorer.expandToCurrent',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'NavPaneExpandToCurrentFolder','0','1')]},
 {id:'explorer.ntfsColor',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'ShowEncryptCompressedColor','0','1')]},
 {id:'explorer.showAllFolders',category:'Explorer',refresh:'ExplorerRefresh',diff:[d(adv,'NavPaneShowAllFolders','0','1')]},
 {id:'taskbar.endTask',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv+'\\TaskbarDeveloperSettings','TaskbarEndTask','missingKey','1')]},
 {id:'taskbar.alignLeft',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'TaskbarAl','1','0')]},
 {id:'taskbar.lastActiveClick',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'LastActiveClick','missingValue','1')]},
 {id:'ux.disableShake',category:'Taskbar',refresh:'SignOut',diff:[d(adv,'DisallowShaking','missingValue','1')]},
 {id:'taskbar.clockSeconds',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'ShowSecondsInSystemClock','0','1')]},
 {id:'taskbar.hideTaskView',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'ShowTaskViewButton','1','0')]},
 {id:'taskbar.hideSearch',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d('Software\\Microsoft\\Windows\\CurrentVersion\\Search','SearchboxTaskbarMode','1','0')]},
 {id:'taskbar.hideWidgets',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'TaskbarDa','1','0')]},
 {id:'ux.snappyMenus',category:'Taskbar',refresh:'SignOut',diff:[s('Control Panel\\Desktop','MenuShowDelay','"400"','"20"'),s('Control Panel\\Desktop\\WindowMetrics','MinAnimate','"1"','"0"')]},
 {id:'ux.disableTransparency',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d('Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize','EnableTransparency','1','0')]},
 {id:'ux.bestPerformanceVisuals',category:'Taskbar',refresh:'SignOut',diff:[d(adv,'TaskbarAnimations','1','0'),d(adv,'ListviewAlphaSelect','1','0'),d(adv,'ListviewShadow','1','0')]},
 {id:'ux.fastShutdown',category:'Taskbar',refresh:'SignOut',diff:[s('Control Panel\\Desktop','WaitToKillAppTimeout','"20000"','"5000"'),s('Control Panel\\Desktop','HungAppTimeout','"5000"','"2000"')]},
 {id:'ux.jpegWallpaperQuality',category:'Taskbar',refresh:'SignOut',diff:[d('Control Panel\\Desktop','JPEGImportQuality','missingValue','100')]},
 {id:'taskbar.noBadges',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'TaskbarBadges','1','0')]},
 {id:'taskbar.hideCopilotButton',category:'Taskbar',refresh:'ExplorerRefresh',diff:[d(adv,'ShowCopilotButton','1','0')]},
 {id:'input.noMouseAccel',category:'Input',refresh:'SignOut',diff:[s('Control Panel\\Mouse','MouseSpeed','"1"','"0"'),s('Control Panel\\Mouse','MouseThreshold1','"6"','"0"'),s('Control Panel\\Mouse','MouseThreshold2','"10"','"0"')]},
 {id:'input.noStickyKeysPrompt',category:'Input',refresh:'SignOut',diff:[s('Control Panel\\Accessibility\\StickyKeys','Flags','"510"','"506"')]},
 {id:'gaming.disableGameDvr',category:'Input',refresh:'SignOut',diff:[d('System\\GameConfigStore','GameDVR_Enabled','1','0'),d('Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR','AppCaptureEnabled','1','0')]},
 {id:'input.noFilterKeysPrompt',category:'Input',refresh:'SignOut',diff:[s('Control Panel\\Accessibility\\Keyboard Response','Flags','"126"','"122"')]},
 {id:'gaming.disableFsoGlobal',category:'Input',refresh:'SignOut',diff:[
  d('System\\GameConfigStore','GameDVR_FSEBehaviorMode','0','2'),
  d('System\\GameConfigStore','GameDVR_HonorUserFSEBehaviorMode','0','1'),
  d('System\\GameConfigStore','GameDVR_DXGIHonorFSEWindowsCompatible','0','1')
 ]},
 {id:'gaming.hideGameBarTips',category:'Input',refresh:'SignOut',diff:[d('Software\\Microsoft\\GameBar','ShowStartupPanel','1','0'),d('Software\\Microsoft\\GameBar','UseNexusForGameBarEnabled','1','0')]},
 {id:'input.noToggleKeysPrompt',category:'Input',refresh:'SignOut',diff:[s('Control Panel\\Accessibility\\ToggleKeys','Flags','"62"','"58"')]},
 {id:'input.printScreenSnip',category:'Input',refresh:'SignOut',diff:[d('Control Panel\\Keyboard','PrintScreenKeyForSnippingEnabled','0','1')]},
 {id:'input.focusScroll',category:'Input',refresh:'SignOut',diff:[d('Control Panel\\Desktop','MouseWheelRouting','2','0')]},
 {id:'start.section',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d(pol+'Explorer','HideRecommendedSection','missingKey','1')]},
 {id:'start.sites',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d(pol+'Explorer','HideRecommendedPersonalizedSites','missingKey','1')]},
 {id:'spotlight.thirdParty',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d(pol+'CloudContent','DisableThirdPartySuggestions','missingKey','1')]},
 {id:'privacy.tailored',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d(pol+'CloudContent','DisableTailoredExperiencesWithDiagnosticData','missingKey','1')]},
 {id:'privacy.advertisingId',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d('Software\\Microsoft\\Windows\\CurrentVersion\\AdvertisingInfo','Enabled','1','0')]},
 {id:'privacy.noTips',category:'Privacy',refresh:'SignOut',privacy:true,diff:[
  d(cdm,'SubscribedContent-338389Enabled','1','0'),
  d(cdm,'SubscribedContent-338393Enabled','1','0'),
  d(cdm,'SubscribedContent-353694Enabled','1','0'),
  d(cdm,'SubscribedContent-310093Enabled','1','0'),
  d(cdm,'SoftLandingEnabled','1','0')
 ]},
 {id:'privacy.noLockTips',category:'Privacy',refresh:'SignOut',privacy:true,diff:[
  d(cdm,'RotatingLockScreenOverlayEnabled','1','0'),
  d(cdm,'SubscribedContent-338387Enabled','1','0')
 ]},
 {id:'privacy.noConsumerFeatures',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d(pol+'CloudContent','DisableWindowsConsumerFeatures','missingKey','1')]},
 {id:'privacy.noFeedbackPrompts',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d('Software\\Microsoft\\Siuf\\Rules','NumberOfSIUFInPeriod','missingKey','0'),d('Software\\Microsoft\\Siuf\\Rules','PeriodInNanoSeconds','missingKey','0')]},
 {id:'privacy.noFinishSetupNag',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d('Software\\Microsoft\\Windows\\CurrentVersion\\UserProfileEngagement','ScoobeSystemSettingEnabled','1','0')]},
 {id:'privacy.noSearchHighlights',category:'Privacy',refresh:'SignOut',privacy:true,diff:[d('Software\\Microsoft\\Windows\\CurrentVersion\\SearchSettings','IsDynamicSearchBoxEnabled','1','0')]},
 {id:'ai.recall',category:'Privacy',refresh:'Policy only',scope:'ReadOnlyDiagnostic',privacy:true,diff:[d(pol+'WindowsAI','DisableAIDataAnalysis','missingKey','1')]},
 {id:'ai.clickToDo',category:'Privacy',refresh:'Policy only',scope:'ReadOnlyDiagnostic',privacy:true,diff:[d(pol+'WindowsAI','DisableClickToDo','missingKey','1')]},
 {id:'ai.copilot',category:'Privacy',refresh:'Policy only',scope:'ReadOnlyDiagnostic',privacy:true,diff:[d(pol+'WindowsCopilot','TurnOffWindowsCopilot','missingKey','1')]}
]
const catalog=tweakIds.map(id=>{
 const spec=specs.find(x=>x.id===id)!
 return {...spec,scope:spec.scope??'Hkcu',revision:1,compatible:true,privacy:!!spec.privacy}
})
let ubr=1
const history=new Map<string,{values:string[],ubr:number}>()
function list(privacy:boolean,undo=false){
 return catalog.map(x=>{
  const saved=history.get(x.id),ai=x.scope!=='Hkcu'
  const on=!ai&&x.diff.every(d=>d.now===d.next)
  const before=!!saved&&x.diff.every((d,i)=>d.now===saved.values[i])
  const conflict=!!saved&&!on&&!before
  const diff=privacy?null:x.diff.map((d,i)=>{
   const original=saved?.values[i]??d.now
   return {...d,next:undo?original:d.next,before:original}
  })
  return {...x,diff,on,saved:!!saved,stage:saved?'applied':null,blocked:ai||conflict||on,
   osBuild:26100,ubr,buildChanged:!!saved&&saved.ubr!==ubr,before,after:on,desired:on,
   drift:!!saved&&!on,conflict,reason:ai?'Policy only':null,
   user:ai&&!privacy?'missingValue':null,machine:ai&&!privacy?(x.id==='ai.recall'?'1':'missingKey'):null}
 })
}
function validate(ids:string[]){
 if(!Array.isArray(ids)||!ids.length||ids.length>64||ids.length!==new Set(ids).size||
  ids.some(id=>!catalog.some(x=>x.id===id&&x.scope==='Hkcu')))throw Error()
 return ids
}
let plan:{planId:string,undo:boolean,ids:string[],snapshot:string,expires:number}|undefined
export function simulate(method:string,p:any,privacy:boolean){
 const rows=list(privacy)
 switch(method){
  case 'tweaks.list':case 'tweaks.recheck':return rows
  case 'tweaks.refresh':return true
  case 'tweaks.simulate':{
   ubr++
   const active=catalog.filter(x=>history.has(x.id)&&x.diff.every(d=>d.now===d.next))
   active.slice(0,2).forEach((x,i)=>x.diff.forEach((d,j)=>{
    d.now=i?(d.kind==='REG_SZ'?'"9"':'9'):history.get(x.id)!.values[j]
   }))
   return list(privacy)
  }
  case 'tweaks.export':return {profile:JSON.stringify({schema:1,catalog:1,ids:validate(p.ids)})}
  case 'tweaks.import':{
   if(new TextEncoder().encode(p.profile).length>32768)throw Error()
   const data=JSON.parse(p.profile)
   if(data.schema!==1||data.catalog!==1||Object.keys(data).length!==3||(p.profile.match(/:/g)||[]).length!==3)throw Error()
   return {ids:validate(data.ids)}
  }
  case 'tweaks.prepare':{
   const undo=p.action==='undo',ids=validate(p.ids)
   const selected=list(privacy,undo).filter(x=>ids.includes(x.id))
   if(selected.some(x=>undo?!x.saved:x.blocked))throw Error()
   const planId=crypto.randomUUID()
   plan={planId,undo,ids,snapshot:JSON.stringify(rows),expires:Date.now()+60000}
   return {planId,rows:selected,ids,osBuild:26100,ubr,privacyMode:privacy,ttl:60}
  }
  case 'tweaks.execute':{
   const current=plan
   plan=undefined
   if(!current||!p.confirmed||current.planId!==p.planId||Date.now()>=current.expires||current.snapshot!==JSON.stringify(rows))throw Error()
   const results=current.ids.map(id=>{
    const row=rows.find(x=>x.id===id)!
    if(row.conflict)return {id,status:'conflict'}
    const x=catalog.find(x=>x.id===id)!
    if(!history.has(id))history.set(id,{values:x.diff.map(d=>d.now),ubr})
    x.diff.forEach((d,i)=>d.now=current.undo?history.get(id)!.values[i]:d.next)
    if(current.undo)history.delete(id)
    return {id,status:current.undo&&row.before?'unchanged':'ok'}
   })
   return {done:results.filter(x=>x.status!=='conflict').length,results}
  }
  default:throw Error()
 }
}

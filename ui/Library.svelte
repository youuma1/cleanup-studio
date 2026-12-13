<script lang="ts">
 import {FolderPlus,Gamepad2} from '@lucide/svelte'
 import {onMount} from 'svelte'
 import {call} from './rpc'
 type Game={id:string,source:string,name:string,path:string,bytes:number,workshop:number,shaders:number,played:string|null,partial:boolean}
 type Library={games:Game[],gpu:number,skipped:number,folders:string[]}
 let {privacy,t,size,busy=$bindable()}:{privacy:boolean,t:(a:string,b:string)=>string,size:(n:number)=>string,busy:string}=$props()
 let data=$state<Library>(),query=$state(''),sort=$state('size'),error=$state(false)
 const colors=['var(--mint)','var(--blue)','#be88ec','#ec9b67','#db7198','#89b24c','#a0acbc']
 const weight=(x:Game)=>x.bytes+x.workshop+x.shaders
 const games=$derived(data?.games??[])
 const groups=$derived([...new Set(games.map(x=>x.source))].map(name=>({name,n:games.filter(x=>x.source===name).reduce((a,x)=>a+weight(x),0)})).sort((a,b)=>b.n-a.n))
 const total=$derived(groups.reduce((a,x)=>a+x.n,0))
 const visible=$derived(games.filter(x=>(x.source+' '+(privacy?'':x.name)).toLowerCase().includes(query.toLowerCase())).sort((a,b)=>sort==='size'?weight(b)-weight(a):(a.played??'z').localeCompare(b.played??'z')))
 async function load(method='games',params={}){
   if(busy)return
   busy='games';error=false
   try{data=await call<Library>(method,params)}catch{error=true}finally{busy=''}
 }
 onMount(()=>{void load()})
</script>
<div class="heading"><h1><Gamepad2/>{t('Games','Игры')}</h1><button disabled={!!busy||privacy} class="primary" onclick={()=>load('games.add')}><FolderPlus/>{t('Library folder','Папка библиотеки')}</button></div>
{#if error}<p role="alert">{t('Could not complete operation','Операция не выполнена')}</p>{/if}
{#if data}
<article>
 <div class="row"><strong>{size(total)}</strong> · {games.length} {t('titles','игр')} <small>{t('Skipped','Пропущено')} · {data.skipped}</small></div>
 <div class="bar">{#each groups as g,i}<div style:flex={g.n} style:background={colors[i%7]}></div>{/each}</div>
 <div class="legend">{#each groups as g,i}<span><i style:background={colors[i%7]}></i>{g.name} · {size(g.n)}</span>{/each}</div>
 <p>GPU · {size(data.gpu)} — {t('Clearing shader caches forces recompilation. Uninstall games in the launcher.','После очистки шейдеров потребуется перекомпиляция. Удаляйте игры через лаунчер.')}</p>
 {#if !privacy}{#each data.folders as path,index}<div class="row">{path}<button disabled={!!busy} onclick={()=>load('games.remove',{index})}>{t('Forget folder','Убрать из списка')}</button></div>{/each}{/if}
</article>
<div class="heading"><input class="field" placeholder={t('Find a game or launcher','Игра или лаунчер')} bind:value={query}/>
<select bind:value={sort}><option value="size">{t('Largest first','По размеру')}</option><option value="age">{t('Oldest played first','Давно не запускались')}</option></select></div>
{#each visible as g}
 <article class="game">
 <div><strong>{privacy?'••••':g.name}</strong>{g.source} · {t('Last played','Последний запуск')} · {g.played?new Date(g.played).toLocaleDateString(document.documentElement.lang):t('Unknown','Неизвестно')}
 {#if !privacy}<p>{g.path}</p>{/if}</div>
 <div><strong>{g.partial?'≥ ':''}{size(weight(g))}</strong>{t('Game','Игра')} {size(g.bytes)}
 {#if g.source==='Steam'} · Workshop {size(g.workshop)} · {t('Shaders','Шейдеры')} {size(g.shaders)}{/if}
 {#if !privacy}<button onclick={()=>call('games.open',{id:g.id}).catch(()=>error=true)}>{t('Open in Explorer','Открыть в Проводнике')} ↗</button>{/if}</div>
 </article>
{:else}<p>{t('No games found','Игры не найдены')}</p>{/each}
{/if}
<style>
 .bar,.legend,.legend span,.game{display:flex;align-items:center;gap:12px}
 .bar{margin:18px 0;border-radius:8px;overflow:hidden;gap:2px}.bar div{height:16px}
 .legend{flex-wrap:wrap;font-weight:600}.game{justify-content:space-between;margin-bottom:8px;font-size:13px;color:var(--muted);overflow-wrap:anywhere}
 .game strong{color:var(--ink);margin-bottom:6px}.game p{margin:4px 0}.game button{color:var(--mint);padding:6px 0}.game>div{max-width:60%}
</style>
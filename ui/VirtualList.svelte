<script lang="ts" generics="T">
 import type {Snippet} from 'svelte'
 let {
   items,
   itemHeight = 42,
   height = 360,
   overscan = 8,
   empty,
   row
 }: {
   items: T[]
   itemHeight?: number
   height?: number
   overscan?: number
   empty?: Snippet
   row: Snippet<[T, number]>
 } = $props()

 let viewport = $state<HTMLDivElement>()
 let scrollTop = $state(0)
 let viewHeight = $state(360)

 let effectiveHeight = $derived(Math.max(120, viewHeight || height))
 let totalHeight = $derived(items.length * itemHeight)
 let startIndex = $derived(Math.max(0, Math.floor(scrollTop / itemHeight) - overscan))
 let endIndex = $derived(Math.min(items.length, Math.ceil((scrollTop + effectiveHeight) / itemHeight) + overscan))
 let visible = $derived(items.slice(startIndex, endIndex))
 let offsetY = $derived(startIndex * itemHeight)

 $effect(() => {
   void items.length
   if (viewport && scrollTop > Math.max(0, totalHeight - effectiveHeight)) {
     viewport.scrollTop = 0
     scrollTop = 0
   }
 })

 function onScroll(e: Event) {
   const el = e.currentTarget as HTMLDivElement
   scrollTop = el.scrollTop
   if (el.clientHeight > 0 && el.clientHeight !== viewHeight) viewHeight = el.clientHeight
 }

 export function scrollToIndex(index: number) {
   if (!viewport || index < 0 || index >= items.length) return
   const top = index * itemHeight
   const bottom = top + itemHeight
   const curTop = viewport.scrollTop
   const curBottom = curTop + (viewport.clientHeight || height)
   if (top < curTop) viewport.scrollTop = top
   else if (bottom > curBottom) viewport.scrollTop = Math.max(0, bottom - (viewport.clientHeight || height))
   scrollTop = viewport.scrollTop
 }
</script>

<div
  class="vlist"
  style:max-height={height + 'px'}
  bind:this={viewport}
  onscroll={onScroll}
  data-virtual-total={items.length}
>
  {#if items.length === 0}
    {@render empty?.()}
  {:else}
    <div class="vlist-spacer" style:height={totalHeight + 'px'}>
      <div class="vlist-window" style:transform={`translateY(${offsetY}px)`}>
        {#each visible as item, i (startIndex + i)}
          {@render row(item, startIndex + i)}
        {/each}
      </div>
    </div>
  {/if}
</div>

<style>
  .vlist{overflow-y:auto;overflow-x:hidden;position:relative;margin-top:12px}
  .vlist-spacer{position:relative;width:100%}
  .vlist-window{position:absolute;top:0;left:0;right:0;will-change:transform}
</style>

export const labelsFor=(t:(a:string)=>string):Record<string,string>=>({
  apps:t('Installed'),winget:t('Updates'),left:t('Leftovers'),
  history:t('History'),pins:t('Pins'),startup:t('Startup'),
  tweaks:t('Windows tweaks'),appx:t('Store apps'),storage:t('System reserves'),
  extensions:t('Show file extensions'),hidden:t('Show hidden files'),
  classic:t('Classic context menu'),web:t('Disable web search in Start'),
  animations:t('Reduce window animations'),start:t('Hide Start recommendations'),
  suggestions:t('Disable Start suggestions'),settings:t('Hide tips in Settings'),
  lock:t('Hide lock screen tips'),ads:t('Disable advertising ID'),
  safe:t('Safe'),caution:t('Caution'),protected:t('Protected by Windows'),
  all:t('All'),on:t('Enabled'),off:t('Disabled'),broken:t('Broken'),
  analyze:t('Analyze WinSxS'),cleanup:t('Clean WinSxS'),vss:t('Restore points · VSS')
 })

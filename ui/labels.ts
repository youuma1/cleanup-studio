export const tweakIds=[
 'extensions','hidden','explorer.launchToPc','explorer.searchHistory',
 'explorer.classicMenu','explorer.compactMode','explorer.fullPath','explorer.noSyncAds','explorer.noRecentFiles','explorer.showEmptyDrives',
 'explorer.noClipchampMenu','explorer.statusBar','explorer.noCheckBoxes','explorer.separateProcess','explorer.noSharingWizard','explorer.expandToCurrent',
 'explorer.ntfsColor',
 'explorer.showAllFolders',
 'taskbar.endTask','taskbar.alignLeft','taskbar.lastActiveClick','ux.disableShake',
 'taskbar.clockSeconds','taskbar.hideTaskView','taskbar.hideSearch','taskbar.hideWidgets','ux.snappyMenus',
 'ux.disableTransparency','ux.bestPerformanceVisuals','ux.fastShutdown','ux.jpegWallpaperQuality','taskbar.noBadges','taskbar.hideCopilotButton',
 'input.noMouseAccel','input.noStickyKeysPrompt','gaming.disableGameDvr','input.noFilterKeysPrompt',
 'gaming.disableFsoGlobal','gaming.hideGameBarTips','input.noToggleKeysPrompt','input.printScreenSnip',
 'input.focusScroll',
 'start.section','start.sites','spotlight.thirdParty','privacy.tailored','privacy.advertisingId','privacy.noTips','privacy.noLockTips',
 'privacy.noConsumerFeatures','privacy.noFeedbackPrompts','privacy.noFinishSetupNag','privacy.noSearchHighlights',
 'ai.recall','ai.clickToDo','ai.copilot'
]
export const labelsFor=(t:(a:string)=>string):Record<string,string>=>({
  apps:t('Installed'),winget:t('Updates'),left:t('Leftovers'),
  history:t('History'),pins:t('Pins'),startup:t('Startup'),
  tweaks:t('Windows tweaks'),appx:t('Store apps'),storage:t('System reserves'),
  ...Object.fromEntries(tweakIds.slice(2).map(id=>[id,t(id)])),
  extensions:t('Show file extensions'),hidden:t('Show hidden files'),
  classic:t('Classic context menu'),web:t('Disable web search in Start'),
  animations:t('Reduce window animations'),start:t('Hide Start recommendations'),
  suggestions:t('Disable Start suggestions'),settings:t('Hide tips in Settings'),
  lock:t('Hide lock screen tips'),ads:t('Disable advertising ID'),
  safe:t('Safe'),caution:t('Caution'),protected:t('Protected by Windows'),
  all:t('All'),on:t('Enabled'),off:t('Disabled'),broken:t('Broken'),
  analyze:t('Analyze WinSxS'),cleanup:t('Clean WinSxS'),vss:t('Restore points · VSS')
 })

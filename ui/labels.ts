export const labelsFor=(t:(a:string,b:string)=>string):Record<string,string>=>({
  apps:t('Installed','Установленные'),winget:t('Updates','Обновления'),left:t('Leftovers','Остатки программ'),
  history:t('History','Журнал'),pins:t('Pins','Закрепления'),startup:t('Startup','Автозагрузка'),
  tweaks:t('Windows tweaks','Твики Windows'),appx:t('Store apps','Приложения Store'),storage:t('System reserves','Системные резервы'),
  extensions:t('Show file extensions','Показывать расширения файлов'),hidden:t('Show hidden files','Показывать скрытые файлы'),
  classic:t('Classic context menu','Классическое контекстное меню'),web:t('Disable web search in Start','Убрать веб-поиск в Пуске'),
  animations:t('Reduce window animations','Уменьшить анимацию окон'),start:t('Hide Start recommendations','Скрыть рекомендации в Пуске'),
  suggestions:t('Disable Start suggestions','Отключить предложения в Пуске'),settings:t('Hide tips in Settings','Скрыть советы в Параметрах'),
  lock:t('Hide lock screen tips','Скрыть советы на экране блокировки'),ads:t('Disable advertising ID','Отключить рекламный ID'),
  safe:t('Safe','Безопасно'),caution:t('Caution','Осторожно'),protected:t('Protected by Windows','Защищено Windows'),
  all:t('All','Все'),on:t('Enabled','Включено'),off:t('Disabled','Отключено'),broken:t('Broken','Битые'),
  analyze:t('Analyze WinSxS','Анализ WinSxS'),cleanup:t('Clean WinSxS','Очистить WinSxS'),vss:t('Restore points · VSS','Точки восстановления · VSS')
 })

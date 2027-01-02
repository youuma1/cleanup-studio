"""Check recovery, app health and storage panels with synthetic demo data."""
import json
import re
import sys
from pathlib import Path

from playwright.sync_api import expect, sync_playwright


ROOT = Path(__file__).resolve().parents[1]
DEMO = (ROOT / 'docs/demo/index.html').as_uri()
LANGS = ('en', 'ru', 'de', 'es', 'fr', 'zh-CN', 'ja', 'pt-BR', 'cs')
THEMES = ('Dark', 'Light', 'Midnight', 'Graphite', 'AMOLED', 'High Contrast')
SIZES = ((910, 512), (1280, 800), (1920, 1080), (3840, 2160))
SCALES = (1, 1.25, 1.5, 1.75, 2, 2.25, 2.5)

MEASURE = """selector=>{
  const targets=[...document.querySelectorAll(selector)];
  const context=document.createElement('canvas').getContext('2d',{willReadFrequently:true});
  const rgb=color=>{
    context.clearRect(0,0,1,1);
    context.fillStyle=color;
    context.fillRect(0,0,1,1);
    return [...context.getImageData(0,0,1,1).data];
  };
  const lum=c=>c.slice(0,3).reduce((sum,v,i)=>{
    v/=255;
    return sum+[.2126,.7152,.0722][i]*(v<=.04045?v/12.92:((v+.055)/1.055)**2.4);
  },0);
  const visible=e=>e.getClientRects().length&&!e.closest('[inert]');
  const overflow=targets.flatMap(e=>[e,...e.querySelectorAll('button,summary,small')])
    .filter(e=>visible(e)&&e.scrollWidth>e.clientWidth+3).map(e=>e.innerText.slice(0,60));
  if(document.documentElement.scrollWidth>innerWidth+2)overflow.push('document');
  let minimum=Infinity, worst='';
  for(const root of targets){
    for(const node of root.querySelectorAll('small, p, summary, .entry b, button:not(:disabled)')){
      if(!visible(node)||!node.textContent.trim())continue;
      let bg=[255,255,255], layers=[];
      for(let n=node;n;n=n.parentElement)layers.unshift(rgb(getComputedStyle(n).backgroundColor));
      for(const layer of layers)bg=bg.map((c,i)=>c+(layer[i]-c)*layer[3]/255);
      const a=lum(bg),b=lum(rgb(getComputedStyle(node).color));
      const ratio=(Math.max(a,b)+.05)/(Math.min(a,b)+.05);
      if(ratio<minimum){minimum=ratio;worst=node.textContent.trim().slice(0,60);}
    }
  }
  return {overflow,minimum,worst};
}"""

with sync_playwright() as pw:
    browser = pw.chromium.launch(channel='msedge', headless=True)
    stats = {theme: float('inf') for theme in THEMES}
    for lang in (('en',) if '--english-only' in sys.argv else LANGS):
        labels = json.loads((ROOT / 'locales' / f'{lang}.json').read_text('utf8'))
        page = browser.new_page(viewport=dict(width=1280, height=800), reduced_motion='reduce')
        session = page.context.new_cdp_session(page)
        page.goto(DEMO+'?drift')
        page.locator('[data-settings]').click()
        page.locator('.lang-select').select_option(lang)

        def click(label):
            page.get_by_role('button', name=labels[label], exact=True).first.click()

        def capture(name, focus=None):
            if lang != 'en' or '--screenshots' not in sys.argv or name not in (
                'updates','self-diagnostics','shell-new','disk-treemap','audit-timeline','system-readiness'
            ):
                return
            page.emulate_media(forced_colors='none')
            page.evaluate("document.documentElement.dataset.theme='Dark'")
            session.send('Emulation.clearDeviceMetricsOverride')
            page.set_viewport_size(dict(width=1440, height=1000))
            if focus:
                page.locator(focus).evaluate("e=>e.scrollIntoView({block:'center'})")
            page.screenshot(path=ROOT / 'docs/screenshots' / (name + '.png'), animations='disabled')

        def sweep(selector):
            expect(page.locator(selector).first).to_be_visible()
            for theme in THEMES:
                page.emulate_media(forced_colors='active' if theme == 'High Contrast' else 'none')
                page.evaluate('t=>document.documentElement.dataset.theme=t', theme)
                for width, height in SIZES:
                    for scale in SCALES:
                        session.send('Emulation.setDeviceMetricsOverride', {
                            'width': width, 'height': height, 'deviceScaleFactor': scale, 'mobile': False,
                        })
                        result = page.evaluate(MEASURE, selector)
                        context = (lang, theme, width, height, scale, selector)
                        assert not result['overflow'], (context, result['overflow'])
                        if result['minimum'] is not None:
                            stats[theme] = min(stats[theme], result['minimum'])
                            assert result['minimum'] >= 4.5, (context, result)
            session.send('Emulation.clearDeviceMetricsOverride')
            page.emulate_media(forced_colors='none')
            page.set_viewport_size(dict(width=1280, height=800))

        click('Dev Space')
        page.locator('[data-venv-scan]').click()
        choose = page.locator('[data-venv-results] input')
        expect(choose.first).to_be_disabled()
        expect(choose.last).not_to_be_checked()
        expect(page.locator('[data-venv-move]')).to_be_disabled()
        choose.last.focus()
        page.keyboard.press('Space')
        expect(choose.last).to_be_checked()
        sweep('[data-venv-results]')
        capture('dev-git', '[data-venv-results]')
        page.locator('[data-venv-move]').click()
        sweep('[data-venv-outcome]')
        page.locator('[data-venv-restore]').click()
        expect(page.locator('[data-venv-outcome]')).to_have_count(0)

        click('Cleanup')
        click('System reserves')
        page.locator('[data-network-diag]').click()
        page.locator('[data-dead-assoc]').click()
        remove = page.locator('[data-association-remove]')
        expect(remove).to_be_disabled()
        page.locator('[data-dead-assoc-results] input').first.check()
        sweep('[data-network-results], [data-dead-assoc-results]')
        capture('system-readiness', '[data-network-results]')
        remove.click()
        page.locator('[data-dead-assoc-results]').get_by_role('button', name=labels['Undo Center']).click()

        click('Apps')
        click('Updates')
        sweep('[data-due]')
        page.locator('.wg-summary-actions').get_by_role('button',name=re.compile('^'+re.escape(labels['Update all']))).click()
        expect(page.locator('[data-queue-preview]')).to_be_visible()
        sweep('[data-queue-preview]')
        capture('updates')
        page.locator('dialog[open]').get_by_role('button',name=labels['Cancel'],exact=True).click()
        page.locator('[data-due] button').click()
        expect(page.locator('[data-review]')).to_have_count(2)
        sweep('[data-review]')
        page.locator('[data-review] button').first.click()
        expect(page.locator('[data-review]')).to_have_count(1)
        click('Updates')
        policy = page.locator('[data-update-policy]').first
        policy.locator('xpath=ancestor::details').locator('summary').click()
        policy.locator('input').fill('Compatibility')
        policy.locator('select').select_option('30')
        sweep('[data-update-policy]:not(details:not([open]) *)')
        policy.locator('xpath=ancestor::details').locator('summary').click()
        config = page.locator('[data-package-config]')
        config.locator('summary').click()
        config.get_by_role('button', name=labels['Check'], exact=True).click()
        expect(config).to_contain_text('Chocolatey')
        expect(config).to_contain_text('MSIX')
        sweep('[data-package-config]')
        capture('update-sources', '[data-package-config]')

        env = page.locator('.env-card details').first
        env.locator('summary').first.click()
        env.get_by_role('button', name=labels['Import preset'], exact=False).click()
        page.locator('[data-migration-diff] summary').click()
        sweep('[data-migration-diff]')
        capture('environment-preview', '[data-migration-diff]')

        page.locator('[data-settings]').click()
        click('Security & Transparency')
        page.locator('[data-bundle-diff]').click()
        sweep('[data-bundle-diff-results]')
        capture('trust-diff', '[data-bundle-diff-results]')

        self_check=page.locator('[data-self-check]')
        reset=self_check.get_by_role('button',name=labels['Reset stale caches'],exact=True)
        expect(reset).to_be_disabled()
        self_check.get_by_role('button',name=labels['Check'],exact=True).click()
        expect(self_check).to_contain_text(labels['Corrupt'])
        sweep('[data-self-check]')
        capture('self-diagnostics','[data-self-check]')
        sweep('[data-audit-timeline]')
        sweep('[data-audit-retention]')
        capture('audit-timeline','[data-audit-timeline]')
        sweep('[data-stale-reference]')
        self_check.get_by_role('button',name=labels['Export audit script']).click()
        expect(self_check).to_contain_text(labels['Saved'])
        reset.click()
        expect(reset).to_be_disabled()
        expect(self_check).to_contain_text(labels['Quarantine'])

        if lang == 'en':
            expect(page.locator('[data-audit-capacity]')).to_contain_text('/ 500')
            history=page.locator('.audit-list')
            page.locator('[data-audit-retention] select').select_option('180')
            page.locator('[data-audit-retention] button').click()
            expect(history.get_by_text('update-check',exact=True)).to_have_count(0)
            history.locator('summary').click()
            history.get_by_role('button',name=labels['Undo Center']+' #1',exact=True).click()
            expect(page.locator('[data-linked-undo]')).to_be_focused()
            page.locator('[data-settings]').click()
            click('Security & Transparency')
            history.locator('summary').click()
            history.get_by_role('button',name=labels['Undo Center']+' #2',exact=True).click()
            expect(page.get_by_text(labels['Entry was already removed or restored externally. List refreshed.'],exact=True)).to_be_visible()
        click('Dashboard')
        drift=page.locator('[data-startup-drift]')
        expect(drift).to_contain_text(labels['New']+' 2')
        sweep('[data-startup-drift]')
        capture('dashboard')
        drift.get_by_role('button',name=labels['Compare'],exact=True).click()
        expect(page.locator('[data-boot-history]')).to_contain_text('Example Sync')

        boot=page.locator('[data-boot-history]')
        boot.get_by_role('button',name=labels['Export report']+' · JSON').click()
        expect(boot).to_contain_text(labels['Saved'])
        sweep('[data-boot-history]')
        capture('startup-diff', '[data-boot-timeline]')

        click('Startup')
        shell = page.locator('[data-shell-new]')
        shell.locator('summary').click()
        shell.get_by_role('button', name=labels['Check'], exact=True).click()
        expect(shell).to_contain_text('.example')
        expect(shell).to_contain_text('Example Writer.lnk')
        sweep('[data-shell-new]')
        capture('shell-new','[data-shell-new]')
        shell.get_by_role('button',name=labels['Disable'],exact=True).first.click()
        expect(shell.get_by_role('button',name=labels['Undo Center'])).to_be_visible()

        click('Disk Space')
        click('X-Ray')
        marker=page.locator('[data-storage-marker]')
        expect(marker.filter(has_text=labels['Hard links deduplicated']).first).to_be_visible()
        expect(marker.filter(has_text=labels['Cloud-only']).first).to_be_visible()
        expect(marker.filter(has_text=labels['Sparse / compressed']).first).to_be_visible()
        sweep('[data-storage-marker]')
        sweep('[data-tree-presets]')
        page.locator('[data-tree-presets] button').first.click()
        page.keyboard.press('Escape')
        capture('disk-treemap')
        models=page.locator('button.item').filter(has_text='Models').first
        models.focus()
        page.keyboard.press('ArrowDown')
        expect(models).not_to_be_focused()
        page.keyboard.press('ArrowUp')
        expect(models).to_be_focused()
        page.keyboard.press('Enter')
        expect(page.locator('.breadcrumbs .crumb').last).to_contain_text('Models')
        page.keyboard.press('Alt+ArrowLeft')
        expect(page.locator('.breadcrumbs .crumb')).to_have_count(1)
        page.locator('.tree-meta input').fill('Models >1gb')
        expect(page.locator('button.item').filter(has_text='Models').first).to_be_visible()
        expect(page.locator('button.item').filter(has_text='Backups')).to_have_count(0)
        page.locator('.tree-meta input').fill('')
        page.locator('.breadcrumbs .crumb').first.focus()
        page.keyboard.press('Alt+ArrowRight')
        expect(page.locator('.breadcrumbs .crumb').last).to_contain_text('Models')
        click('Cleanup')
        click('Duplicates')
        click('Choose folder')
        expect(page.get_by_text(labels['Folder'], exact=True).last).to_be_visible()
        sweep('.dup-dock')
        capture('duplicates', '.dup-dock')
        page.close()
        print('PASS Sprint 14–21 panels', lang, flush=True)
    print('Minimum contrast by theme', {key: round(value, 3) for key, value in stats.items()})
    print('PASS', len(LANGS)*len(THEMES)*len(SIZES)*len(SCALES), 'browser configurations per panel group')
    browser.close()

"""Headless Edge, synthetic offline data only."""
import os
import json
import re
from pathlib import Path
from playwright.sync_api import sync_playwright, expect

root = Path(__file__).resolve().parents[1]
issues = set()


def layout(page, label):
    problems = page.evaluate("""() => {
      const bad = []
      if (document.documentElement.scrollWidth > innerWidth) bad.push('page')
      for (const n of document.querySelectorAll('button, article, dialog[open], [data-id]')) {
        if (!n.clientWidth || !n.checkVisibility()) continue
        if (n.scrollWidth > n.clientWidth+2)
          bad.push(n.tagName+' '+n.className+' '+n.innerText.slice(0,35))
        if (n.matches('button') && !n.innerText.trim() && !n.ariaLabel)
          bad.push('unnamed '+n.outerHTML.slice(0,90))
      }
      return bad
    }""")
    issues.update((label, x) for x in problems)


def review(page, trigger, label):
    trigger.focus()
    page.keyboard.press('Enter')
    dialog = page.locator('dialog[open]')
    expect(dialog).to_be_visible()
    layout(page, label)
    for key in ['Tab']*4 + ['Shift+Tab']*4:
        page.keyboard.press(key)
        assert dialog.evaluate('d=>d.contains(document.activeElement)'), (label, key)
    page.keyboard.press('Escape')
    expect(dialog).to_be_hidden()
    expect(trigger).to_be_focused()


with sync_playwright() as pw:
    browser = pw.chromium.launch(channel='msedge', headless=True)
    for path in sorted((root/'locales').glob('*.json')):
        if path.stem == 'metadata':
            continue
        t = json.loads(path.read_text(encoding='utf8'))
        page = browser.new_page(viewport=dict(width=920, height=680))
        page.set_default_timeout(3000)
        page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
        page.locator('[data-settings]').click()
        page.locator('.lang-select').select_option(path.stem)

        def button(key):
            return page.get_by_role('button', name=t[key], exact=True)

        def visit(key):
            target = button(key).first
            target.focus()
            page.keyboard.press('Enter')
            expect(target).to_have_class(re.compile('active'))
            expect(target).to_have_attribute('aria-current', 'page')
            layout(page, path.stem+' '+key)

        rail = page.locator('header button:enabled, header select:enabled')
        controls = [control for control in rail.all() if control.is_visible()]
        controls[0].focus()
        for key, sequence in [('Tab', controls[1:]), ('Shift+Tab', controls[-2::-1])]:
            for control in sequence:
                page.keyboard.press(key)
                expect(control).to_be_focused(timeout=1000)

        for key in ['Dashboard','Cleanup','Disk Space','AI Radar','Duplicates','Dev Space','Unlocker']:
            visit(key)
            if key == 'Dashboard':
                expect(page.get_by_role('heading', name=t['Only in the earlier snapshot'])).to_be_visible()
                expect(page.get_by_text(t['Snapshots retain a limited set of folders. A missing entry cannot confirm deletion or free space.'])).to_be_visible()
            if key == 'Dev Space':
                page.get_by_role('button',name='Docker / WSL2 & '+t['Caches'],exact=True).press('Enter')
                button('Inspect storage').press('Enter')
                overlap = page.locator('.cache-row').filter(has_text=t['This folder overlaps another cache. Review both paths before removing files manually.'])
                expect(overlap).to_have_count(2)
                for row in overlap.all():
                    expect(row.get_by_role('checkbox')).to_be_disabled()
                button('Select all').press('Enter')
                expect(overlap.locator('input:checked')).to_have_count(0)
                button('Rescan').press('Enter')
                expect(overlap).to_have_count(2)
                expect(button('Move to Quarantine')).to_be_disabled()
                layout(page,path.stem+' cache inspector')
            if key == 'AI Radar':
                search = page.get_by_role('searchbox', name=t['Search'])
                search.fill('__no_matches__')
                button('Safe Reclaim Plan').press('Enter')
                expect(search).to_have_value('')
                expect(page.locator('input[type=checkbox]:checked').first).to_be_visible()
                expect(page.locator('input[type=checkbox]:checked')).to_have_count(2)
                expect(page.locator('.model-row').filter(has_text='Orbit:').locator('input:checked')).to_have_count(0)
                trigger=page.locator('.action-dock .danger-cta')
                review(page,trigger,path.stem+' AI deletion')
                trigger.press('Enter')
                confirmation=page.locator('dialog[open]')
                expect(confirmation).to_contain_text(t['Estimated bytes'])
                assert '42000000000' in re.sub(r'[^0-9]', '', confirmation.locator('b').inner_text())
                expect(confirmation.locator('li')).to_have_count(page.locator('input[type=checkbox]:checked').count())
                expect(confirmation.get_by_role('button',name=t['Cancel'],exact=True)).to_be_focused()
                page.keyboard.press('Enter')
                expect(confirmation).to_have_count(0)
                expect(trigger).to_be_focused()
                search.fill('__no_matches__')
                search.fill('')
                expect(button('Move to Quarantine')).to_be_disabled()
                expect(page.locator('input[type=checkbox]:checked')).to_have_count(0)
        visit('Tweaks')
        expect(page.locator('html')).to_have_attribute('lang',path.stem)
        page.locator('.overview summary').press('Enter')
        layout(page, path.stem+' presets')
        page.locator('[data-id="extensions"] input').press('Space')
        review(page, page.locator('article.bar .active'), path.stem+' review')
        visit('Apps')
        button('Updates').first.press('Enter')
        page.get_by_role('checkbox', name=t['Select']).first.press('Space')
        search = page.get_by_role('searchbox', name=t['Search'])
        search.fill('__no_matches__')
        expect(page.locator('button.active').filter(has_text=t['Update']+' ·')).to_be_disabled()
        search.fill('')
        choice = page.get_by_role('checkbox', name=t['Select']).first
        expect(choice).not_to_be_checked()
        choice.press('Space')
        review(page, page.locator('button.active').filter(has_text=t['Update']+' ·'), path.stem+' updates')
        for key in ['Startup', 'Games', 'Undo Center']:
            visit(key)
        expect(page.get_by_role('searchbox', name=t['Search'])).to_be_visible()
        expect(button('Refresh')).to_be_visible()
        visit('Games')
        page.locator('details summary').filter(has_text=t['Folders']).press('Enter')
        finding=page.locator('details .game').filter(has_text=t['Pending downloads'])
        finding.get_by_role('button',name=t['Move to Quarantine'],exact=True).press('Enter')
        expect(page.get_by_role('status').filter(has_text=re.compile('^'+re.escape(t['Quarantined'])+'$'))).to_be_visible()
        expect(page.locator('[data-summary]')).to_be_visible()
        expect(finding).to_have_count(0)
        visit('Quarantine')
        search = page.get_by_role('searchbox', name=t['Search path'])
        kind = page.get_by_role('combobox', name=t['All types'])
        kind.select_option('Duplicate')
        expect(page.locator('[data-days="30"]')).to_be_disabled()
        page.locator('[data-days="14"]').press('Enter')
        expect(page.get_by_text('Archive-45.zip')).to_have_count(0)
        page.keyboard.press('Escape')
        kind.select_option('')
        search.fill('Archive-19')
        expect(page.locator('[data-days="30"]')).to_be_disabled()
        page.locator('[data-days="14"]').press('Enter')
        preview = page.locator('[data-preview]')
        expect(preview).to_be_visible()
        expect(page.get_by_text('Archive-45.zip')).to_have_count(0)
        assert '20971520' in re.sub(r'[^0-9]', '', preview.inner_text())
        expect(preview.get_by_role('button', name=t['Cancel'], exact=True)).to_be_focused()
        assert preview.bounding_box()['height'] < page.viewport_size['height']/2
        layout(page, path.stem+' filtered purge')
        page.keyboard.press('Escape')
        expect(page.locator('[data-days="14"]')).to_be_focused()
        search.fill('')
        expect(page.get_by_text('Archive-45.zip')).to_be_visible()
        page.get_by_role('checkbox', name=re.compile('Archive-19')).press('Space')
        search.fill('Archive-45')
        expect(button('Delete permanently')).to_be_disabled()
        page.get_by_role('checkbox', name=re.compile('Archive-45')).press('Space')
        button('Check selected').press('Enter')
        expect(page.locator('[data-integrity="occupied"]')).to_have_text(t['Original location occupied'])
        chip = page.locator('[data-check-filter="occupied"]')
        expect(chip).to_be_visible()
        expect(chip).to_have_attribute('aria-pressed', 'true')
        layout(page, path.stem+' vault check')
        button('Delete permanently').press('Enter')
        expect(preview).to_be_visible()
        page.locator('[data-confirm]').press('Enter')
        search.fill('')
        expect(page.get_by_text('Archive-45.zip')).to_have_count(0)
        expect(page.get_by_text('Archive-19.zip')).to_be_visible()
        visit('Settings')
        mask = page.get_by_role('switch', name=t['Export with Privacy Mode'], exact=True)
        privacy = page.get_by_role('switch', name=t['Privacy Mode'], exact=True)
        warning = page.get_by_text(t['This report can include file paths and app names.'], exact=True)
        expect(mask).to_be_checked()
        mask.press('Space')
        expect(warning).to_be_visible()
        group = page.get_by_role('group', name=t['Export report'], exact=True)
        assert group.bounding_box()['height'] < 120, path.stem
        layout(page, path.stem+' private data warning')
        privacy.press('Space')
        expect(mask).to_be_disabled()
        expect(mask).to_be_checked()
        expect(warning).to_have_count(0)
        privacy.press('Space')
        expect(mask).to_be_enabled()
        expect(mask).to_be_checked()
        def simulate_export(ext, success):
            page.locator('#demo output').evaluate('(node) => node.hidden = true')
            page.get_by_role('button', name=ext+' ↗', exact=True).press('Enter')
            expect(page.locator('#demo output')).to_be_visible()
            expect(page.locator('#demo output')).to_have_text(t['Demo only. No file was saved.'])
            expect(page.get_by_text(t[success], exact=True)).to_have_count(0)
        for ext in ['HTML', 'JSON']:
            simulate_export(ext, 'Report saved')
        page.locator('#demo output').evaluate('(node) => node.hidden = true')
        page.get_by_role('button', name=t['Export preset'], exact=True).press('Enter')
        expect(page.locator('#demo output')).to_be_visible()
        expect(page.locator('#demo output')).to_have_text(t['Demo only. No file was saved.'])
        expect(page.get_by_text(t['Saved'], exact=True)).to_have_count(0)
        expect(page.get_by_role('button', name=t['Export preset'], exact=True)).to_be_visible()
        button('Security & Transparency').press('Enter')
        auto = page.get_by_role('switch', name=t['Check for updates at startup'])
        expect(auto).not_to_be_checked()
        auto.press('Space')
        expect(auto).to_be_checked()
        button('Check for updates').press('Enter')
        expect(page.locator('.release-box time')).to_be_visible()
        expect(button('Install and restart')).to_have_count(0)
        layout(page, path.stem+' update status')
        for ext in ['JSON', 'TXT']:
            simulate_export(ext, 'Audit log exported.')
        print('PASS keyboard', path.stem)
        page.close()
    # Extend only the synthetic vault fixture in this isolated browser context.
    page = browser.new_page(viewport=dict(width=910, height=512), reduced_motion='reduce')
    page.add_init_script("""
      const originalSet = Map.prototype.set
      Map.prototype.set = function(key, value) {
        if(key==='sample-45' && value?.kind==='Disk'){
          Map.prototype.set = originalSet
          for(let index=3;index<10004;index++){
            const id='item-'+index
            originalSet.call(this,id,{...value,id,name:id+'.zip',date:index===3?'invalid':value.date})
          }
        }
        return originalSet.call(this,key,value)
      }
    """)
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    expect(page.locator('.vault b')).to_have_text('10004')
    page.locator('.vault').press('Enter')
    rows=page.locator('fieldset label')
    expect(rows).to_have_count(100)
    expect(page.locator('[data-days="14"]')).to_be_disabled()
    def vault_button(name):
        return page.get_by_role('button',name=name,exact=True)
    page.get_by_role('button',name=re.compile('Select page')).press('Enter')
    vault_button('Next page').press('Enter')
    expect(page.locator('fieldset input:checked')).to_have_count(0)
    rows.first.locator('input').press('Space')
    vault_button('Delete permanently').press('Enter')
    expect(page.locator('[data-preview]')).to_contain_text('101')
    vault_button('Next page').press('Enter')
    expect(rows).to_have_count(1)
    page.keyboard.press('Escape')
    expect(vault_button('Delete permanently')).to_be_focused()
    expect(page.locator('fieldset input:checked')).to_have_count(1)
    page.get_by_role('searchbox',name='Search path').fill('item-3.zip')
    expect(rows).to_have_count(1)
    expect(rows.first).to_contain_text('Unknown')
    expect(vault_button('Delete permanently')).to_be_disabled()
    layout(page,'vault paging')
    print('PASS 10004 groups, bounded rows, cross-page review, invalid date, filter reset')
    page.close()
    page = browser.new_page(viewport=dict(width=910, height=512))
    page.add_init_script("""
      const originalMap = Array.prototype.map
      Array.prototype.map = function(callback, context) {
        const rows = originalMap.call(this, callback, context)
        if(this[0]==='Orbit Frontier'){
          for(let index=6;index<205;index++)
            rows.push({...rows[0],id:'game-'+index,name:'Synthetic game '+index,bytes:1024,played:'invalid'})
        }
        if(this[0]==='Unmatched folders' && this[1]==='Orphaned Workshop'){
          for(let index=4;index<203;index++)
            rows.push({...rows[0],id:'finding-'+index,path:'Synthetic folder '+index})
          Array.prototype.map = originalMap
        }
        return rows
      }
    """)
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    page.get_by_role('button',name='Games',exact=True).first.press('Enter')
    game_rows=page.locator('.game-search ~ .game')
    expect(game_rows).to_have_count(100)
    expect(page.locator('details .game')).to_have_count(0)
    game_pages=page.get_by_role('navigation',name='Games')
    assert game_pages.evaluate("el=>getComputedStyle(el).flexDirection")=='row'
    game_pages.get_by_role('button',name='Next page').press('Enter')
    expect(game_pages.get_by_role('status')).to_have_text('101–200 / 205')
    page.get_by_role('searchbox',name='Find a game or launcher').fill('Synthetic game 201')
    expect(game_rows).to_have_count(1)
    expect(game_rows.first).to_contain_text('Unknown')
    page.get_by_role('searchbox',name='Find a game or launcher').fill('')
    expect(game_pages.get_by_role('status')).to_have_text('1–100 / 205')
    page.get_by_role('combobox',name='Sort by').select_option('age')
    expect(game_rows.first).to_contain_text('Echo Drift')
    page.locator('details summary').filter(has_text='Folders').press('Enter')
    expect(page.locator('details .game')).to_have_count(100)
    folder_pages=page.get_by_role('navigation',name='Folders')
    folder_pages.get_by_role('button',name='Next page').press('Enter')
    expect(folder_pages.get_by_role('status')).to_have_text('101–200 / 203')
    expect(game_pages.get_by_role('status')).to_have_text('1–100 / 205')
    print('PASS game and folder pages, unknown dates, search and sort')
    page.close()
    # Force the synthetic rescan to fail after moving a pending download.
    page = browser.new_page(viewport=dict(width=910, height=512))
    page.add_init_script("""
      const filter = Array.prototype.filter
      let findingsCalls = 0
      Array.prototype.filter = function(callback, context) {
        if(this.length===4 && this[0]?.id==='finding0' && this[3]?.id==='finding3' && ++findingsCalls===3){
          Array.prototype.filter=filter
          throw -32000
        }
        return filter.call(this, callback, context)
      }
    """)
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    page.get_by_role('button',name='Games',exact=True).first.press('Enter')
    page.locator('details summary').filter(has_text='Folders').press('Enter')
    page.get_by_role('button',name='Move to Quarantine',exact=True).press('Enter')
    expect(page.get_by_role('status').filter(has_text=re.compile('^Quarantined$'))).to_be_visible()
    expect(page.get_by_role('alert')).to_have_text('Operation unavailable. Check access and scan again.')
    expect(page.locator('[data-summary]')).to_have_count(0)
    page.get_by_role('button',name='Scan games',exact=True).press('Enter')
    expect(page.locator('[data-summary]')).to_be_visible()
    expect(page.get_by_role('button',name='Move to Quarantine',exact=True)).to_have_count(0)
    print('PASS game move result survives a failed refresh')
    page.close()
    # Force Undo Center refresh to fail after a completed rollback.
    page = browser.new_page(viewport=dict(width=910, height=512))
    page.add_init_script("""
      const filter = Array.prototype.filter
      Array.prototype.filter = function(callback, context) {
        if(window.__failUndo && this.length===3 && this[0]?.id==='u-vault'){
          window.__failUndo = false
          Array.prototype.filter = filter
          throw -32000
        }
        return filter.call(this, callback, context)
      }
    """)
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    page.get_by_role('button',name='Undo Center',exact=True).first.press('Enter')
    undo_row = page.locator('article').filter(has_text='Archive-19.zip')
    expect(undo_row).to_be_visible()
    page.evaluate('window.__failUndo = true')
    undo_row.get_by_role('button',name='Undo',exact=True).press('Enter')
    expect(page.get_by_role('status').filter(has_text='Rollback completed.')).to_be_visible()
    expect(page.get_by_role('alert')).to_have_text('Operation unavailable. Check access and scan again.')
    expect(undo_row).to_have_count(0)
    page.get_by_role('button',name='Refresh',exact=True).press('Enter')
    expect(undo_row).to_have_count(0)
    expect(page.locator('article').filter(has_text='Show file extensions')).to_be_visible()
    print('PASS undo rollback survives a failed refresh')
    page.close()
    # Force Hub leftovers refresh to fail after a completed quarantine move.
    page = browser.new_page(viewport=dict(width=910, height=512))
    page.add_init_script("""
      const filter = Array.prototype.filter
      let leftCalls = 0
      Array.prototype.filter = function(callback, context) {
        if(window.__failLeft && this.length===2 && this[0]?.id==='l0' && this[1]?.id==='l1' && ++leftCalls===2){
          window.__failLeft = false
          Array.prototype.filter = filter
          throw -32000
        }
        return filter.call(this, callback, context)
      }
    """)
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    page.get_by_role('button',name='Apps',exact=True).first.press('Enter')
    page.get_by_role('button',name='Leftovers',exact=True).first.press('Enter')
    left_row = page.locator('.entry').filter(has_text='OldRenderSuite')
    expect(left_row).to_be_visible()
    left_row.get_by_role('checkbox').press('Space')
    page.evaluate('window.__failLeft = true')
    page.locator('.action-dock button.active').press('Enter')
    expect(page.get_by_role('status').filter(has_text='Completed · 1 / 1')).to_be_visible()
    expect(page.get_by_role('alert')).to_have_text('Operation unavailable. Check access and scan again.')
    expect(page.locator('.entry')).to_have_count(0)
    page.get_by_role('button',name='Refresh',exact=True).press('Enter')
    expect(left_row).to_have_count(0)
    expect(page.locator('.entry').filter(has_text='LegacyAudioPack')).to_be_visible()
    print('PASS leftovers move survives a failed refresh')
    page.close()
    # Verify Cleanup direct-deletion switch clears selections hidden by a group filter.
    page = browser.new_page(viewport=dict(width=910, height=512))
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    page.get_by_role('button',name='Cleanup',exact=True).first.press('Enter')
    page.get_by_role('button',name='Start scan',exact=True).press('Enter')
    expect(page.locator('.list input[type=checkbox]:checked')).to_have_count(3)
    page.get_by_role('combobox',name='Group').select_option('1')
    expect(page.locator('.list input[type=checkbox]:checked')).to_have_count(1)
    page.get_by_role('switch',name='Permanent deletion · safe caches and Recycle Bin only').press('Space')
    page.get_by_role('combobox',name='Group').select_option('-1')
    expect(page.locator('.list input[type=checkbox]:checked')).to_have_count(0)
    expect(page.locator('.list label').filter(has_text='Temporary files').locator('input')).to_be_disabled()
    print('PASS cleanup direct toggle clears hidden group selections')
    page.close()
    # Verify Dev Space incomplete artifacts cannot be checked individually.
    page = browser.new_page(viewport=dict(width=910, height=512))
    page.add_init_script("""
      const originalMap = Array.prototype.map
      Array.prototype.map = function(callback, context) {
        const rows = originalMap.call(this, callback, context)
        if(this[0]==='node_modules' && this[1]==='target' && rows.length===3){
          rows[1].partial = true
          Array.prototype.map = originalMap
        }
        return rows
      }
    """)
    page.goto((root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')).as_uri())
    page.get_by_role('button',name='Dev Space',exact=True).first.press('Enter')
    page.get_by_role('button',name='Analyze folder',exact=True).first.press('Enter')
    partial_box = page.locator('article label').filter(has_text='target').locator('input[type=checkbox]')
    expect(partial_box).to_be_disabled()
    expect(partial_box).not_to_be_checked()
    page.get_by_role('button',name='Select page',exact=True).press('Enter')
    expect(partial_box).not_to_be_checked()
    print('PASS dev space incomplete artifact checkbox stays disabled')
    page.close()

    page = browser.new_page(viewport=dict(width=920, height=680))
    demo = (root / os.environ.get('CLEANUP_DEMO_HTML', 'docs/demo/index.html')).as_uri()
    page.goto(demo)
    trigger = page.get_by_role('button', name='Commands', exact=True)
    trigger.press('Enter')
    palette = page.get_by_role('dialog', name='Commands')
    search = palette.get_by_role('textbox', name='Search commands…')
    expect(search).to_be_focused()
    search.press('ArrowUp')
    page.wait_for_function("document.querySelector('.command-dialog > div').scrollTop > 0")
    search.press('Escape')
    trigger.press('Enter')
    expect(search).to_be_focused()
    assert palette.locator('div').first.evaluate('list => list.scrollTop') == 0
    search.fill('__no_matches__')
    search.press('Enter')
    expect(palette.get_by_role('status')).to_have_text('No matches')
    search.fill('folder analyze')
    expect(palette.get_by_role('button').first).to_have_text('Analyze folder↵')
    search.dispatch_event('keydown', {'key': 'Enter', 'code': 'Enter', 'isComposing': True})
    expect(palette).to_be_visible()
    search.fill('')
    search.press('Tab')
    expect(palette.get_by_role('button', name='Dashboard', exact=True)).to_be_focused()
    page.keyboard.press('Tab')
    expect(palette.get_by_role('button', name='Smart Scan', exact=True)).to_be_focused()
    page.keyboard.press('Enter')
    expect(page.get_by_role('heading', name='Cleanup', exact=True)).to_be_visible()
    trigger.press('Enter')
    search.fill('disk')
    expect(palette.get_by_role('button').first).to_have_text('Disk Space↵')
    search.press('ArrowDown')
    expect(palette.locator('button.active')).not_to_have_text('Disk Space↵')
    search.press('Escape')
    expect(trigger).to_be_focused()
    page.locator('[data-settings]').click()
    page.locator('.lang-select').select_option('fr')
    fr = json.loads((root / 'locales/fr.json').read_text(encoding='utf8'))
    page.get_by_role('button', name=fr['Commands'], exact=True).press('Enter')
    page.get_by_role('textbox', name=fr['Search commands…']).fill('parametres')
    expect(page.locator('.command-dialog button.active')).to_contain_text(fr['Settings'])
    page.close()
    print('PASS command search, keyboard activation and focus restoration')

    page = browser.new_page(viewport=dict(width=1280, height=800))
    page.goto(demo)
    page.get_by_role('button', name='Commands', exact=True).press('Enter')
    palette = page.get_by_role('dialog', name='Commands')
    psearch = palette.get_by_role('textbox', name='Search commands…')
    psearch.fill('classic menu')
    psearch.press('Enter')
    expect(page.get_by_role('heading', name='Windows tweaks', exact=True)).to_be_visible()
    expect(page.locator('[data-id]')).to_have_count(1)
    expect(page.locator('[data-id="explorer.classicMenu"]')).to_be_visible()
    category_select = page.locator('.overview select').first
    category_select.select_option('Taskbar')
    expect(page.locator('[data-id]')).to_have_count(0)
    page.get_by_role('button', name='Commands', exact=True).press('Enter')
    psearch.fill('classic menu')
    psearch.press('Enter')
    expect(page.locator('[data-id]')).to_have_count(1)
    expect(page.locator('[data-id="explorer.classicMenu"]')).to_be_visible()
    page.locator('button.footer-keys').press('Enter')
    shortcuts_dialog = page.get_by_role('dialog', name='Shortcuts')
    expect(shortcuts_dialog).to_be_visible()
    shortcuts_dialog.get_by_role('button', name='Close', exact=True).press('Enter')
    expect(shortcuts_dialog).to_be_hidden()
    page.get_by_role('button', name='Quarantine', exact=True).click()
    page.get_by_role('searchbox', name='Search path').fill('19 archive')
    expect(page.get_by_text('Archive-19.zip')).to_be_visible()
    page.locator('header nav').get_by_role('button', name='Duplicates', exact=True).click()
    page.get_by_role('button', name='Choose folder', exact=True).click()
    expect(page.locator('.dup-summary')).to_be_visible()
    page.get_by_role('button', name='Keep one per group', exact=True).click()
    expect(page.locator('.dup-dock')).to_contain_text('Selected 1 · 4.00 GB')
    page.get_by_role('button', name='Clear', exact=True).click()
    expect(page.locator('.dup-dock')).to_contain_text('Selected 0 · 0 B')
    page.close()
    print('PASS command palette jump to tweak, shortcuts footer, unified search and duplicates totals')

    page = browser.new_page(viewport=dict(width=390, height=800))
    requests = []
    page.on('request', lambda request: requests.append(request.url))
    for fragment, heading in [
        ('smart-scan', 'Cleanup'), ('disk-x-ray', 'Disk Space'), ('ai-radar', 'AI Radar'),
        ('windows-tweaks', 'Windows tweaks'), ('invalid', 'Dashboard'),
    ]:
        page.goto('about:blank')
        page.goto(f'{demo}#{fragment}')
        expect(page.get_by_role('heading', name=heading, exact=True)).to_be_visible()
        if fragment == 'smart-scan':
            expect(page.locator('.list input[type=checkbox]:checked')).to_have_count(3)
            expect(page.get_by_role('switch', name='Permanent deletion · safe caches and Recycle Bin only')).not_to_be_checked()
        if fragment == 'disk-x-ray':
            expect(page.get_by_role('group', name='Tree + Treemap', exact=True)).to_be_visible()
            page.get_by_role('button', name='Largest Files', exact=True).click()
            files_search = page.get_by_role('searchbox', name='Search', exact=True)
            files_search.fill('__no_matching_file__')
            expect(page.get_by_text('No matches', exact=True)).to_be_visible()
            page.get_by_role('button', name='Clear', exact=True).click()
            expect(files_search).to_have_value('')
            expect(page.get_by_text('No matches', exact=True)).not_to_be_visible()
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth'), fragment
    page.evaluate("window.location.hash = '#ai-radar'")
    expect(page.get_by_role('heading', name='AI Radar', exact=True)).to_be_visible()
    page.evaluate("window.location.hash = '#windows-tweaks'")
    expect(page.get_by_role('heading', name='Windows tweaks', exact=True)).to_be_visible()
    page.evaluate("window.location.hash = '#disk-x-ray'")
    expect(page.get_by_role('button', name='Cancel', exact=True)).to_be_visible()
    page.evaluate("window.location.hash = '#ai-radar'")
    expect(page.get_by_role('heading', name='AI Radar', exact=True)).to_be_visible()
    page.go_back()
    expect(page.get_by_role('heading', name='Disk Space', exact=True)).to_be_visible()
    page.go_forward()
    expect(page.get_by_role('heading', name='AI Radar', exact=True)).to_be_visible()
    page.evaluate("""Object.defineProperty(navigator, 'clipboard', {
        configurable: true, value: {writeText: async () => {throw new Error('Denied')}}
    })""")
    share = page.get_by_role('button', name='Share', exact=True)
    share.press('Enter')
    share_dialog = page.get_by_role('dialog', name='Share the demo')
    link = share_dialog.get_by_role('textbox', name='Public demo link')
    expect(link).to_have_value('https://youuma1.github.io/cleanup-studio/demo/#ai-radar')
    share_dialog.get_by_role('button', name='Copy link').press('Enter')
    expect(share_dialog.get_by_role('status')).to_have_text('Copy the selected link manually.')
    assert link.evaluate('input => input.selectionEnd - input.selectionStart === input.value.length')
    page.evaluate("navigator.clipboard.writeText = async value => {window.copiedDemoLink = value}")
    share_dialog.get_by_role('button', name='Copy link').press('Enter')
    expect(share_dialog.get_by_role('status')).to_have_text('Link copied.')
    assert page.evaluate('window.copiedDemoLink') == link.input_value()
    link.press('Escape')
    expect(share_dialog).not_to_be_visible()
    expect(share).to_be_focused()
    assert not [url for url in requests if url.startswith(('http:', 'https:'))], requests
    page.close()
    print('PASS offline demo routes, browser history and sharing at mobile width')

    page = browser.new_page(viewport=dict(width=920, height=680))
    page.add_init_script("""
      Object.defineProperty(Array.prototype, 'then', {
        configurable: true,
        get() {
          if (this.length !== 3 || this[0]?.Letter !== 'C' || this[2]?.Format !== 'exFAT') return
          delete Array.prototype.then
          return (_, reject) => reject(-32000)
        }
      })
    """)
    page.goto(demo)
    page.get_by_role('button', name='Disk Space', exact=True).press('Enter')
    error = page.get_by_role('status').filter(has_text='Multi-Drive Overview · Unavailable')
    expect(error).to_be_visible()
    page.get_by_role('button', name='Refresh', exact=True).press('Enter')
    expect(page.locator('.drives button')).to_have_count(3)
    expect(error).not_to_be_visible()
    page.close()
    print('PASS drive overview recovers after a failed request')

    page = browser.new_page(viewport=dict(width=1280, height=800))
    page.goto(f'{demo}#ai-radar')
    expect(page.get_by_role('heading', name='AI Radar', exact=True)).to_be_visible()
    page.get_by_role('searchbox', name='Search').fill('__nomatch_ai__')
    expect(page.get_by_text('No matches', exact=True)).to_be_visible()
    page.get_by_role('button', name='Reset', exact=True).click()
    expect(page.locator('.model-row')).not_to_have_count(0)
    page.get_by_role('button', name='Games', exact=True).click()
    page.get_by_role('searchbox', name='Find a game or launcher').fill('__nomatch_game__')
    expect(page.get_by_text('No matches', exact=True)).to_be_visible()
    page.get_by_role('button', name='Reset', exact=True).click()
    expect(page.locator('.game')).not_to_have_count(0)
    page.get_by_role('button', name='Undo Center', exact=True).click()
    page.get_by_role('searchbox', name='Search').fill('__nomatch_undo__')
    expect(page.get_by_text('No matches', exact=True)).to_be_visible()
    page.get_by_role('button', name='Reset', exact=True).click()
    expect(page.get_by_role('button', name='Undo', exact=True).first).to_be_visible()
    page.locator('[data-settings]').click()
    page.get_by_role('switch', name='Privacy Mode', exact=True).click()
    page.get_by_role('button', name='AI Radar', exact=True).click()
    page.locator('details summary').first.click()
    expect(page.get_by_text('C:\\Models\\Ollama')).to_have_count(0)
    page.close()
    print('PASS empty filter reset across views and AI locations privacy masking')

    page = browser.new_page(viewport=dict(width=320, height=800))
    landing = (root / 'docs/index.html').as_uri()
    page.goto(f'{landing}?lang=en')
    page.get_by_role('link', name='Download for Windows', exact=True).press('Enter')
    expect(page).to_have_url(re.compile(r'#download$'))
    for architecture in ['x64', 'arm64']:
        expect(page.get_by_role('link', name=f'Standalone-{architecture}.zip', exact=True)).to_be_visible()
    expect(page.get_by_role('region', name='Comparison with other Windows tools')).to_be_visible()
    expect(page.get_by_role('button', name='Copy command', exact=True)).to_be_visible()
    page.get_by_role('button', name='Switch language', exact=True).click()
    expect(page.get_by_role('heading', name='Узнайте, чем занят ваш диск в Windows')).to_be_visible()
    expect(page.get_by_role('columnheader', name='Сборка', exact=True)).to_be_visible()
    expect(page.get_by_role('link', name='Подпись кода', exact=True)).to_be_visible()
    page.goto(f'{landing}?lang=ru#download')
    expect(page.get_by_role('heading', name='Скачать Cleanup Studio v1.8.1')).to_be_visible()
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    page.get_by_role('button', name='Переключить язык', exact=True).click()
    expect(page.get_by_role('heading', name='Find what’s filling your Windows drive')).to_be_visible()
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    if not os.environ.get('CLEANUP_DEMO_HTML'):
        page.get_by_role('link', name=re.compile('^Review a cleanup')).press('Enter')
        expect(page).to_have_url(re.compile(r'#smart-scan$'))
        expect(page.get_by_role('heading', name='Cleanup', exact=True)).to_be_visible()
        expect(page.get_by_role('link', name='Get for Windows')).to_have_attribute(
            'href', 'https://youuma1.github.io/cleanup-studio/#download')
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
    page.close()
    print('PASS download choices and demo entry at 320px')
    page = browser.new_page(viewport=dict(width=1100, height=760))
    page.goto(demo)
    impact = page.locator('.impact')
    expect(impact).to_contain_text('Moved to Quarantine: 20.00 GB')
    expect(impact).to_contain_text('Transfers in the 100 most recent audit entries')
    expect(impact).to_contain_text('Space change unknown')
    impact.get_by_role('button', name='Preview PNG', exact=True).click()
    expect(impact.locator('canvas')).to_be_visible()
    impact.get_by_role('button', name='Sunset', exact=True).click()
    expect(impact.get_by_role('button', name='Sunset', exact=True)).to_have_attribute('aria-pressed', 'true')
    page.close()
    print('PASS dashboard impact excludes purge and uninstall estimates')

    page = browser.new_page(viewport=dict(width=1280, height=820))
    page.goto(demo)
    expect(page.locator('.welcome')).to_be_visible()
    page.locator('.welcome').get_by_role('button', name='Skip', exact=True).click()
    expect(page.locator('.welcome')).to_have_count(0)
    raf_calls = page.evaluate("""() => new Promise(resolve => {
        let count = 0
        const orig = window.requestAnimationFrame
        window.requestAnimationFrame = cb => { count++; return orig.call(window, cb) }
        setTimeout(() => { window.requestAnimationFrame = orig; resolve(count) }, 600)
    })""")
    assert raf_calls == 0, f'Expected 0 idle rAF calls, got {raf_calls}'
    page.goto(f'{demo}#disk-x-ray')
    expect(page.get_by_role('button', name='Sunburst', exact=True)).to_be_visible()
    page.get_by_role('button', name='Sunburst', exact=True).click()
    expect(page.locator('.sunburst > svg')).to_be_visible()
    # Verify ring slices == legend rows and percentages sum to 100% (within rounding tolerance)
    ring_count = page.locator('.sunburst > svg path').count()
    legend_rows = page.locator('.sunburst .sb-row')
    assert ring_count == legend_rows.count() and 1 <= ring_count <= 8
    pct_sum = sum(float(legend_rows.nth(i).locator('small').inner_text().rstrip('%')) for i in range(ring_count))
    assert 99.5 <= pct_sum <= 100.5, f'Sunburst percentages drifted: {pct_sum}'
    # Keyboard-only select + drill-down without mouse double-click
    legend_rows.first.locator('button').first.press('Enter')
    expect(page.locator('.xray-inspector')).to_be_visible()
    page.locator('.sunburst .sb-open').first.press('Enter')
    expect(page.locator('.breadcrumbs button')).to_have_count(3)
    page.get_by_role('button', name='Back', exact=True).click()
    page.get_by_role('button', name='Largest Files', exact=True).click()
    page.get_by_role('button', name='> 1 GB', exact=True).click()
    expect(page.get_by_role('button', name='> 1 GB', exact=True)).to_have_attribute('aria-pressed', 'true')
    page.goto(f'{demo}#ai-radar')
    expect(page.get_by_text('Shared layer graph')).to_be_visible()
    expect(page.locator('.pill-badge', has_text='Q6').first).to_be_visible()
    page.locator('header nav').get_by_role('button', name='Duplicates', exact=True).click()
    page.get_by_role('button', name='Choose folder', exact=True).click()
    # Demo has C:\Archive\Replay.mp4 (14d ago, 21 chars) and C:\Backup\Replay.mp4 (2d ago, 20 chars)
    archive_cb = page.get_by_role('checkbox', name=re.compile(r'Select copy .*Archive\\Replay\.mp4'))
    backup_cb = page.get_by_role('checkbox', name=re.compile(r'Select copy .*Backup\\Replay\.mp4'))
    page.get_by_role('button', name='Keep newest', exact=True).click()
    expect(archive_cb).to_be_checked()
    expect(backup_cb).to_be_disabled()
    expect(backup_cb).not_to_be_checked()
    page.get_by_role('button', name='Keep oldest', exact=True).click()
    expect(backup_cb).to_be_checked()
    expect(archive_cb).to_be_disabled()
    expect(archive_cb).not_to_be_checked()
    page.get_by_role('button', name='Keep shortest path', exact=True).click()
    expect(archive_cb).to_be_checked()
    expect(backup_cb).to_be_disabled()
    expect(page.get_by_role('button', name=re.compile(r'Move to Quarantine · 1'))).to_be_enabled()
    page.locator('[data-settings]').click()
    page.locator('.theme-tile', has_text='Light').click()
    expect(page.locator('html')).to_have_attribute('data-theme', 'Light')
    page.locator('.theme-tile', has_text='Dark').click()
    expect(page.locator('html')).to_have_attribute('data-theme', 'Dark')
    page.goto(f'{landing}?lang=en')
    page.get_by_role('tab', name='AI Radar', exact=True).click()
    expect(page.locator('#hero-img')).to_have_attribute('src', re.compile(r'ai-radar\.png$'))
    page.close()
    print('PASS flagship UI flows, zero idle rAF, theme tiles and hero tabs')

    page = browser.new_page(viewport=dict(width=1280, height=820))
    page.add_init_script("""
        const origParse = Date.parse
        Date.parse = value => window.__invalidateDupDates ? NaN : origParse(value)
    """)
    page.goto(demo)
    page.locator('header nav').get_by_role('button', name='Duplicates', exact=True).click()
    page.evaluate('window.__invalidateDupDates = true')
    page.get_by_role('button', name='Choose folder', exact=True).click()
    expect(page.get_by_role('button', name='Keep newest', exact=True)).to_be_disabled()
    expect(page.get_by_role('button', name='Keep oldest', exact=True)).to_be_disabled()
    expect(page.get_by_role('button', name='Keep shortest path', exact=True)).to_be_enabled()
    expect(page.get_by_text('Date: Unknown').first).to_be_visible()
    page.close()
    print('PASS missing duplicate dates disable Keep newest/oldest without position fallback')
    browser.close()
assert not issues, sorted(issues)

"""Run against the built, offline demo with Python Playwright and installed Edge."""
import base64
import hashlib
import os
import json
from pathlib import Path
import re

from playwright.sync_api import expect, sync_playwright

root = Path(__file__).resolve().parents[1]
demo = root / os.environ.get('CLEANUP_DEMO_HTML','docs/demo/index.html')
html = demo.read_text(encoding='utf8')
code = html.split('<script type="module">')[1].split('</script>')[0]
digest = base64.b64encode(hashlib.sha256(code.encode()).digest()).decode()
assert "script-src 'sha256-" + digest + "'" in html
print('CSP', digest)
ru = json.loads((root / 'locales/ru.json').read_text(encoding='utf8'))


def audit(page):
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.set_default_timeout(4000)
    page.goto(demo.as_uri())
    page.locator('[data-settings]').click()
    page.locator('.lang-select').select_option('ru')

    def button(key):
        return page.get_by_role('button', name=ru[key], exact=True)

    def row(key):
        return page.locator(f'[data-id="{key}"]')

    def layout():
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
        assert page.locator('article, dialog[open]').evaluate_all(
            'nodes => nodes.every(n => n.scrollWidth <= n.clientWidth+1)')
        assert page.locator('article.bar').evaluate('n=>n.getBoundingClientRect().bottom<=innerHeight+1')

    button('Tweaks').click()
    cards = page.locator('[data-id]')
    expect(cards).to_have_count(56)
    assert cards.locator('input').count() == 53
    assert cards.locator(':checked').count() == 0
    assert not row('ai.recall').locator('input').count()
    expect(row('ai.recall')).to_contain_text('HKLM')
    category, quick, preset = page.locator('.overview select').all()
    for group, count in [('Explorer', 18), ('Taskbar', 15), ('Input', 9),
                         ('Start & privacy', 11), ('Windows AI diagnostics', 3), ('', 56)]:
        category.select_option(group)
        expect(cards).to_have_count(count)
    quick.select_option('Caution')
    expect(row('ux.fastShutdown')).to_be_visible()
    expect(row('explorer.ntfsColor')).to_have_count(0)
    quick.select_option('Zero UAC')
    expect(cards).to_have_count(53)
    quick.select_option('')
    for key, count in [('Clean & Safe', 6), ('Windows 11 Classic', 8), ('Performance & Visuals', 5),
                       ('Fewer recommendations', 12), ('Developer', 10), ('Gaming & Speed', 7)]:
        preset.select_option(label=ru[key])
        expect(cards.locator(':checked')).to_have_count(count)
        expect(row('ux.fastShutdown').locator('input')).not_to_be_checked()
        expect(row('gaming.disableFsoGlobal').locator('input')).not_to_be_checked()
        expect(page.locator('dialog[open]')).to_have_count(0)
        button('Clear').click()
    button('Recheck').click()
    quick.select_option('With history')
    expect(cards).to_have_count(0)
    quick.select_option('')
    print('PASS categories, filters, presets, recheck')
    search = page.locator('.overview input')
    search.fill('расширения файлов')
    expect(cards).to_have_count(1)
    search.fill('отличать документы')
    expect(cards).to_have_count(1)
    ext = row('extensions')
    ext.locator('summary').click()
    expect(ext.locator('code')).to_be_visible()
    expect(ext).to_contain_text('HideFileExt · REG_DWORD')
    expect(ext).to_contain_text('Сейчас · 1 → Станет · 0')
    ext.locator('input').check()
    search.fill('MouseThreshold2')
    expect(cards).to_have_count(1)
    mouse = row('input.noMouseAccel')
    mouse.locator('input').check()
    mouse.locator('summary').click()
    expect(mouse.locator('code')).to_have_count(3)
    bar = page.locator('article.bar')
    expect(bar).to_contain_text('Скрыто фильтром · 1')
    bar.get_by_role('button', name='Скрыто фильтром · 1').click()
    expect(cards).to_have_count(2)
    expect(search).to_have_value('')
    expect(page.locator('.filter-bar select').nth(1)).to_be_focused()
    page.locator('.filter-bar select').nth(1).select_option('')
    act = bar.locator('.active')
    act.click()
    dialog = page.locator('dialog[open]')
    expect(dialog.locator('code')).to_have_count(4)
    expect(dialog).to_contain_text('HideFileExt')
    for scale in [100, 125, 150, 175, 200]:
        page.set_viewport_size(dict(width=144000//scale, height=96000//scale))
        layout()
        print('layout', scale)
    dialog.locator('button').first.click()
    page.set_viewport_size(dict(width=1440, height=960))
    search.fill('')
    expect(ext.locator('input')).to_be_checked()
    page.locator('.overview summary').click()
    profile = page.locator('.overview textarea')
    button('Export preset').click()
    exported = json.loads(profile.input_value())
    assert exported == dict(schema=1, catalog=1, ids=['extensions', 'input.noMouseAccel'])
    button('Clear').click()
    for data, error in [('{', 'Invalid profile'), (json.dumps(dict(exported, ids=['bad'])), 'Unknown ID'),
                        (json.dumps(dict(exported, path='bad')), 'Invalid profile')]:
        profile.fill(data)
        button('Import preset').click()
        expect(page.locator('.overview')).to_contain_text(ru[error])
        expect(act).to_have_count(0)
    profile.fill(json.dumps(exported))
    button('Import preset').click()
    expect(act).to_contain_text('2')
    act.click()
    accept = dialog.locator('button.active')
    accept.click()
    expect(ext).to_contain_text(ru['Applied'])
    bar.get_by_role('button', name=ru['ExplorerRefresh']).click()
    quick.select_option('With history')
    expect(cards).to_have_count(2)
    button('Import preset').click()
    expect(page.locator('.overview')).to_contain_text(ru['Skipped'])
    expect(act).to_have_count(0)
    button('Simulate Windows update').click()
    quick.select_option('After Windows update')
    expect(cards).to_have_count(2)
    expect(ext).to_contain_text(ru['After Windows update'])
    expect(mouse).to_contain_text(ru['Conflict'])
    expect(mouse.locator('input')).to_be_disabled()
    page.get_by_label(ru['Filter'], exact=True).select_option('Drift')
    expect(cards).to_have_count(2)
    ext.locator('input').check()
    page.get_by_role('button', name=re.compile(ru['Restore selected'])).click()
    expect(dialog.locator('code')).to_have_count(1)
    accept.click()
    expect(cards).to_have_count(1)
    page.get_by_label(ru['Filter'], exact=True).select_option('')
    page.locator('.overview select').last.select_option(label=ru['Undo my changes'])
    act.click()
    expect(dialog).to_contain_text(ru['Conflict'])
    expect(dialog).to_contain_text('Сейчас · 0 → Станет · 1')
    accept.click()
    expect(bar).to_contain_text('1 / 2')
    expect(ext).to_contain_text(ru['Default'])
    expect(mouse).to_contain_text(ru['Conflict'])
    page.locator('[data-settings]').click()
    page.locator('[data-privacy]').check()
    button('Tweaks').first.click()
    page.locator('.overview input[type=password]').wait_for()
    search.fill('HideFileExt')
    expect(cards).to_have_count(0)
    search.fill('extensions')
    ext.locator('summary').click()
    expect(ext).to_contain_text(ru['Privacy Mode'])
    ext.locator('input').check()
    act.click()
    expect(dialog).to_contain_text(ru['Privacy Mode'])
    assert not page.locator('code').count()
    assert 'HKCU' not in page.locator('body').inner_text()
    assert not errors, errors
    print('PASS search, diff, hidden selection, JSON, repair, conflict, undo, privacy')


with sync_playwright() as playwright:
    browser = playwright.chromium.launch(channel='msedge', headless=True)
    audit(browser.new_page(viewport=dict(width=1440, height=960)))
    browser.close()

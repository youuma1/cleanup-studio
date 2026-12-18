"""Headless Edge, synthetic offline data only."""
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
        page.goto((root/'docs/demo/index.html').as_uri())
        page.locator('.lang-select').select_option(path.stem)

        def button(key):
            return page.get_by_role('button', name=t[key], exact=True)

        def visit(key):
            target = button(key).first
            target.focus()
            page.keyboard.press('Enter')
            expect(target).to_have_class(re.compile('active'))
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
        visit('Tweaks')
        expect(page.locator('.language')).to_have_attribute('data-code', path.stem[:2].upper())
        page.locator('.overview summary').press('Enter')
        layout(page, path.stem+' presets')
        page.locator('[data-id="extensions"] input').press('Space')
        review(page, page.locator('article.bar .active'), path.stem+' review')
        visit('Apps')
        button('Updates').first.press('Enter')
        page.get_by_role('checkbox', name=t['Select']).first.press('Space')
        review(page, page.locator('button.active').filter(has_text=t['Update']+' ·'), path.stem+' updates')
        for key in ['Startup', 'Games', 'Undo Center', 'Quarantine', 'Settings']:
            visit(key)
        print('PASS keyboard', path.stem)
        page.close()
    browser.close()
assert not issues, sorted(issues)

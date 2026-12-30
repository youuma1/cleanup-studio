"""Synthetic navigation, disk history and windowed package list stress."""
from pathlib import Path
from playwright.sync_api import sync_playwright, expect

demo = (Path(__file__).resolve().parents[1] / 'docs/demo/index.html').as_uri()
with sync_playwright() as pw:
    browser = pw.chromium.launch(channel='msedge', headless=True)
    page = browser.new_page(viewport=dict(width=1280, height=800), reduced_motion='reduce')
    page.set_default_timeout(7000)
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.goto(demo + '#disk-x-ray')
    crumbs = page.locator('.breadcrumbs .crumb')
    expect(crumbs).to_have_count(1)
    page.locator('.entry .item').first.dblclick()
    expect(crumbs).to_have_count(2)
    child = crumbs.last.inner_text()
    page.keyboard.press('Alt+ArrowLeft')
    expect(crumbs).to_have_count(1)
    page.keyboard.press('Alt+ArrowRight')
    expect(crumbs).to_have_count(2)
    assert crumbs.last.inner_text() == child
    page.goto(demo + '?synthetic#stress-updates')
    nav = page.locator('header nav')
    sections = nav.locator('button[aria-label]').evaluate_all('xs=>xs.map(x=>x.getAttribute("aria-label"))')
    print(sections)
    for i in range(110):
        button = nav.get_by_role('button', name=sections[i % len(sections)], exact=True)
        button.click()
        expect(button).to_have_attribute('aria-current','page')
    nav.get_by_role('button',name='Apps',exact=True).click()
    page.get_by_role('button',name='Updates',exact=True).first.click()
    viewport = page.locator('.vlist').first
    expect(viewport).to_be_visible()
    assert int(viewport.get_attribute('data-virtual-total')) >= 600
    for width,height in [(910,512),(1280,800),(1920,1080),(3840,2160)]:
        page.set_viewport_size(dict(width=width,height=height))
        page.emulate_media(forced_colors='active' if width==1280 else 'none')
        viewport.evaluate("e=>e.scrollIntoView({block:'end'})")
        for fraction in (0,0.25,0.5,0.75,1):
            viewport.evaluate('(e,f)=>e.scrollTop=f*e.scrollHeight',fraction)
            page.wait_for_timeout(80)
            assert 0 < viewport.locator('.wg-card').count() < 40
        last = viewport.locator('.wg-card').last
        expect(last).to_contain_text('Fixture.599')
        expect(last).to_be_in_viewport()
    # Sprint 8 checks: welcome onboarding, ? shortcuts focus return, System Health, Browser Profiles & Support Bundle
    page.set_viewport_size(dict(width=1280,height=800))
    page.emulate_media(forced_colors='none')
    page.goto(demo)
    page.evaluate("localStorage.removeItem('cleanup-studio-welcomed')")
    page.reload()
    expect(page.locator('[data-welcome]')).to_be_visible()
    page.locator('[data-welcome]').get_by_role('button',name='Skip',exact=True).click()
    expect(page.locator('[data-welcome]')).to_have_count(0)
    footer_btn = page.locator('.footer-keys')
    footer_btn.focus()
    page.keyboard.press('?')
    expect(page.locator('#shortcut-heading')).to_be_visible()
    page.keyboard.press('Escape')
    expect(page.locator('#shortcut-heading')).to_be_hidden()
    expect(footer_btn).to_be_focused()
    page.locator('header nav').get_by_role('button',name='Cleanup',exact=True).click()
    page.get_by_role('button',name='System reserves',exact=True).click()
    expect(page.locator('[data-system-health]')).to_be_visible()
    expect(page.locator('[data-browser-profiles]')).to_be_visible()
    page.locator('[data-settings]').click()
    page.get_by_role('button',name='Security & Transparency',exact=True).click()
    page.locator('[data-support-bundle]').click()
    expect(page.get_by_text('summary.txt')).to_be_visible()
    assert not errors, errors[:2]
    print('PASS 110 transitions, disk back/forward, 600+ virtual rows, onboarding, shortcuts, health & support bundle')
    browser.close()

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
    page.goto(demo + '?plan')
    plan = page.locator('[data-space-plan]')
    plan.locator('summary').click()
    expect(plan.locator('button')).to_have_count(7)
    for theme in ['Dark','Light','Midnight','Graphite','AMOLED','High Contrast']:
        page.emulate_media(forced_colors='active' if theme=='High Contrast' else 'none')
        page.evaluate('t=>document.documentElement.dataset.theme=t',theme)
        ratios = plan.evaluate(r"""root=>{
          const ctx=document.createElement('canvas').getContext('2d',{willReadFrequently:true})
          const rgb=s=>{
            ctx.clearRect(0,0,1,1)
            ctx.fillStyle=s
            ctx.fillRect(0,0,1,1)
            const c=ctx.getImageData(0,0,1,1).data
            return [c[0],c[1],c[2],c[3]/255]
          }
          const luminance=c=>c.slice(0,3).reduce((sum,v,i)=>{
            v/=255
            return sum+[.2126,.7152,.0722][i]*(v<=.04045?v/12.92:((v+.055)/1.055)**2.4)
          },0)
          return [...root.querySelectorAll('summary,p,button span,small')].map(e=>{
            let bg=[255,255,255], layers=[]
            for(let n=e;n;n=n.parentElement)layers.unshift(rgb(getComputedStyle(n).backgroundColor))
            for(const layer of layers)bg=bg.map((v,i)=>v+(layer[i]-v)*(layer[3]??1))
            const a=luminance(bg), b=luminance(rgb(getComputedStyle(e).color))
            return (Math.max(a,b)+.05)/(Math.min(a,b)+.05)
          })
        }""")
        print(theme,round(min(ratios),3))
        assert min(ratios)>=4.5, (theme,ratios)
    page.emulate_media(forced_colors='none')
    page.evaluate("document.documentElement.dataset.theme='Dark'")
    plan.locator('button').nth(2).click()
    expect(page.get_by_text('Same or newer version installed',exact=True).first).to_be_visible()
    expect(page.locator('.sweep-dock')).to_have_count(0)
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
    # Sprint 8 + Sprint 10 checks: welcome onboarding, ? shortcuts focus return, System Health, Battery/Power, PATH audit, Health snapshots, Browser Profiles & Support Bundle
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
    expect(page.locator('[data-power-battery]')).to_be_visible()
    page.locator('[data-platform]').click()
    expect(page.locator('[data-platform-results]')).to_contain_text('BSOD 0')
    page.locator('[data-path-audit]').click()
    expect(page.locator('[data-path-audit-results]')).to_contain_text('python.exe')
    page.locator('[data-health-snap]').click()
    expect(page.locator('[data-health-snapshots]')).to_be_visible()
    page.locator('[data-dead-assoc]').click()
    expect(page.locator('[data-dead-assoc-results]')).to_contain_text('oldapp-proto')
    page.locator('[data-savings-btn]').click()
    expect(page.locator('[data-savings-summary]')).to_be_visible()
    page.locator('[data-network-diag]').click()
    expect(page.locator('[data-network-results]')).to_be_visible()
    health_card = page.locator('[data-system-health]')
    for theme in ['Dark','Light','Midnight','Graphite','AMOLED','High Contrast']:
        page.emulate_media(forced_colors='active' if theme=='High Contrast' else 'none')
        page.evaluate('t=>document.documentElement.dataset.theme=t',theme)
        mratios = health_card.evaluate(r"""root=>{
          const ctx=document.createElement('canvas').getContext('2d',{willReadFrequently:true})
          const rgb=s=>{ctx.clearRect(0,0,1,1);ctx.fillStyle=s;ctx.fillRect(0,0,1,1);const c=ctx.getImageData(0,0,1,1).data;return [c[0],c[1],c[2],c[3]/255]}
          const lum=c=>c.slice(0,3).reduce((sum,v,i)=>{v/=255;return sum+[.2126,.7152,.0722][i]*(v<=.04045?v/12.92:((v+.055)/1.055)**2.4)},0)
          return [...root.querySelectorAll('p,span,button,summary,.pill-badge')].filter(e=>e.offsetParent&&e.innerText.trim()).map(e=>{
            let bg=[255,255,255],layers=[]
            for(let n=e;n;n=n.parentElement)layers.unshift(rgb(getComputedStyle(n).backgroundColor))
            for(const layer of layers)bg=bg.map((v,i)=>v+(layer[i]-v)*(layer[3]??1))
            const a=lum(bg),b=lum(rgb(getComputedStyle(e).color))
            return (Math.max(a,b)+.05)/(Math.min(a,b)+.05)
          })
        }""")
        print('HealthMuted',theme,round(min(mratios),3))
        assert min(mratios)>=4.5, ('HealthMuted',theme,mratios)
    page.emulate_media(forced_colors='none')
    page.evaluate("document.documentElement.dataset.theme='Dark'")
    expect(page.locator('[data-browser-profiles]')).to_be_visible()
    page.locator('[data-settings]').click()
    page.locator('[data-backup-import]').click()
    expect(page.locator('[data-backup-diff]')).to_contain_text('theme')
    page.get_by_role('button',name='Security & Transparency',exact=True).click()
    page.locator('[data-support-bundle]').click()
    expect(page.get_by_text('summary.txt')).to_be_visible()
    page.locator('[data-bundle-diff]').click()
    expect(page.locator('[data-bundle-diff-results]')).to_contain_text('WinGet')
    page.locator('header nav').get_by_role('button',name='Dev Space',exact=True).click()
    page.locator('[data-venv-scan]').click()
    expect(page.locator('[data-venv-results]')).to_contain_text('3.12.7')
    assert not errors, errors[:2]
    print('PASS 110 transitions, disk back/forward, 600+ virtual rows, onboarding, shortcuts, health & support bundle')
    browser.close()

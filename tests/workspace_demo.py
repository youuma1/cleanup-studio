"""Exercise the local preview with synthetic data and no native RPC."""
import json
import re
from pathlib import Path
from playwright.sync_api import sync_playwright, expect

root = Path(__file__).resolve().parents[1]
with sync_playwright() as pw:
    browser = pw.chromium.launch(channel="msedge", headless=True)
    for lang in ("en", "ru", "de", "es", "fr", "zh-CN", "ja", "pt-BR", "cs"):
        t = json.loads((root / "locales" / (lang + ".json")).read_text("utf8"))
        page = browser.new_page(viewport={"width": 910, "height": 512}, reduced_motion="reduce")
        page.set_default_timeout(6000)
        page.goto((root / "docs/demo/index.html").as_uri())
        page.locator("[data-settings]").click()
        page.locator(".lang-select").select_option(lang)

        def click(key):
            page.get_by_role("button", name=t[key], exact=True).first.click()

        def panel(key):
            summary = page.locator("summary").filter(has_text=t[key]).first
            summary.click()
            return summary.locator("..")

        def check(section, text):
            expect(section).to_contain_text(text)
            for width, height in ((910, 512), (1280, 800), (1920, 1080)):
                page.set_viewport_size({"width": width, "height": height})
                page.emulate_media(forced_colors="active" if width == 1280 else "none")
                assert section.evaluate("""e=>document.documentElement.scrollWidth<=innerWidth &&
                    [e,...e.querySelectorAll('button')].every(x=>x.scrollWidth<=x.clientWidth+2)"""), (lang, width, text)
            page.emulate_media(forced_colors="none")

        density = page.get_by_role("switch", name=t["Compact lists"], exact=True)
        density.click()
        expect(page.locator("html")).to_have_class(re.compile("compact-lists"))
        env = panel("Environment")
        env.locator("button").filter(has_text=t["Import preset"]).click()
        check(env, "Microsoft.PowerToys")
        env.get_by_role("checkbox").last.check()
        expect(env.get_by_role("button", name=t["Save install script (.ps1)"], exact=False)).to_be_enabled()
        env.get_by_role("button", name=t["Check online"], exact=False).click()
        expect(env).to_contain_text("0.88.0")
        env.get_by_role("button", name=t["Install selected packages"], exact=False).click()
        expect(env).to_contain_text("1/1")
        click("Cleanup")
        rules = panel("Custom cleanup rules")
        rules.locator("input").first.fill("Build cache")
        rules.locator('input[maxlength="64"]').fill("*.tmp;!keep*.tmp")
        rules.locator("form button").click()
        rules.get_by_role("button", name=t["Preview"], exact=True).click()
        check(rules, "sample.tmp")
        rules.locator(".excluded summary").click()
        check(rules, "keep.tmp")
        rules.get_by_role("button", name=t["Move to Quarantine"], exact=False).click()
        expect(rules).to_contain_text("1 / 1")
        click("Apps")
        page.get_by_role("button", name=t["Measure size"], exact=True).first.click()
        expect(page.locator("section")).to_contain_text("+")
        click("Startup")
        page.get_by_role("button", name=t["Browser extensions"], exact=False).click()
        expect(page.locator("section")).to_contain_text("uBlock Origin")
        expect(page.locator("section")).to_contain_text(t["Access to all websites"])
        page.get_by_role("switch", name=t["Group by publisher"], exact=True).click()
        boot = panel("Startup snapshots")
        boot.get_by_role("button", name=t["Compare"], exact=True).click()
        check(boot, "Example Sync")
        boot.get_by_role("button", name=t["Clean start"], exact=False).click()
        expect(boot.locator("select").first).to_have_value(re.compile("^!"))
        click("AI Radar")
        expect(page.locator("section")).to_contain_text(t["Relocated models"])
        expect(page.locator("section")).to_contain_text(t["Multimodal (mmproj)"])
        audit = panel("Ollama store audit")
        audit.get_by_role("button", name=t["Plan store move"], exact=False).first.click()
        check(audit, "OLLAMA_MODELS")
        click("Disk Space")
        expect(page.locator("section")).to_contain_text(t["Bookmarked folders"])
        click("Dashboard")
        wf = panel("Maintenance workflows")
        wf.get_by_role("button", name=t["Preview"], exact=True).first.click()
        check(wf, t["Unified preview"])
        page.close()
        print("PASS workspace", lang)
    browser.close()

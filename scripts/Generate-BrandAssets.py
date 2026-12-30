#!/usr/bin/env python3
"""Deterministic brand asset generator for Cleanup Studio.

Uses Playwright + system Microsoft Edge to render vector-crisp, anti-aliased PNGs:
  - assets/app.ico (multi-layer ICO: 16, 24, 32, 48, 64, 128, 256 px PNG layers)
  - docs/assets/icon.svg (synced from assets/icon.svg)
  - installer/wizard-light.png & installer/wizard-dark.png (328x628, 2x Inno Setup 6.7.1)
  - installer/wizard-small-light.png & installer/wizard-small-dark.png (110x110, 2x transparent)
  - docs/media/social-preview.png & docs/assets/social-preview.png (1280x640)
"""
from __future__ import annotations

import io
import pathlib
import shutil
import struct
import sys
import zlib
from PIL import Image
from playwright.sync_api import sync_playwright

ROOT = pathlib.Path(__file__).resolve().parent.parent
ICON_SVG_PATH = ROOT / "assets" / "icon.svg"
ICON_SVG = ICON_SVG_PATH.read_text(encoding="utf-8")

# Simplified ultra-legible SVG for 16px and 24px layers (bold geometry, zero muddy details)
SMALL_ICON_SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" fill="none">
  <defs>
    <linearGradient id="bg" x1="6" y1="4" x2="58" y2="60" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#143140"/>
      <stop offset="100%" stop-color="#09151e"/>
    </linearGradient>
    <linearGradient id="top" x1="14" y1="12" x2="50" y2="34" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#9effec"/>
      <stop offset="100%" stop-color="#2ad6b7"/>
    </linearGradient>
  </defs>
  <rect x="2" y="2" width="60" height="60" rx="15" fill="url(#bg)" stroke="#48e8c8" stroke-opacity="0.45" stroke-width="2.5"/>
  <path d="M14 41 L32 50 L50 41" stroke="#2c8fa6" stroke-width="5.5" stroke-linecap="round" stroke-linejoin="round"/>
  <path d="M14 31.5 L32 40.5 L50 31.5" stroke="#36cfba" stroke-width="5.5" stroke-linecap="round" stroke-linejoin="round"/>
  <path d="M32 13 L50 22.5 L32 32 L14 22.5 Z" fill="url(#top)"/>
</svg>"""


def optimize_png(png: bytes) -> bytes:
    """Re-pack PNG IDAT chunks with maximum zlib compression (pure stdlib, lossless)."""
    if not png.startswith(b"\x89PNG\r\n\x1a\n"):
        return png
    pos = 8
    idat = bytearray()
    other_before = []
    other_after = []
    seen_idat = False
    while pos + 8 <= len(png):
        length = struct.unpack(">I", png[pos : pos + 4])[0]
        ctype = png[pos + 4 : pos + 8]
        data = png[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if ctype == b"IDAT":
            idat.extend(data)
            seen_idat = True
        elif ctype in (b"IHDR", b"PLTE", b"tRNS", b"IEND"):
            chunk = ctype + data
            packed = struct.pack(">I", len(data)) + chunk + struct.pack(">I", zlib.crc32(chunk) & 0xFFFFFFFF)
            (other_after if seen_idat else other_before).append(packed)
    raw = zlib.decompress(bytes(idat))
    best = zlib.compress(raw, level=9)
    idat_chunk = b"IDAT" + best
    packed_idat = struct.pack(">I", len(best)) + idat_chunk + struct.pack(">I", zlib.crc32(idat_chunk) & 0xFFFFFFFF)
    out = b"\x89PNG\r\n\x1a\n" + b"".join(other_before) + packed_idat + b"".join(other_after)
    return out if len(out) < len(png) else png


def optimize_ico_png(png: bytes) -> bytes:
    """Compact PNG layer for app.ico: indexed 8-bit PNG with full alpha when smaller."""
    base = optimize_png(png)
    im = Image.open(io.BytesIO(base)).convert("RGBA")
    q = im.quantize(colors=256, method=Image.Quantize.FASTOCTREE, dither=Image.Dither.NONE)
    buf = io.BytesIO()
    q.save(buf, format="PNG", optimize=True, compress_level=9)
    cand = optimize_png(buf.getvalue())
    return cand if len(cand) < len(base) else base


def pack_ico(layers: list[tuple[int, bytes]]) -> bytes:
    """Pack PNG buffers into a standard Windows multi-resolution ICO file."""
    count = len(layers)
    header = struct.pack("<HHH", 0, 1, count)
    offset = 6 + 16 * count
    entries = bytearray()
    payload = bytearray()
    for size, png in layers:
        w = 0 if size >= 256 else size
        h = 0 if size >= 256 else size
        entries.extend(struct.pack("<BBBBHHII", w, h, 0, 0, 1, 32, len(png), offset))
        payload.extend(png)
        offset += len(png)
    return header + bytes(entries) + bytes(payload)


def wizard_html(dark: bool) -> str:
    if dark:
        bg = "linear-gradient(165deg, #10212d 0%, #0b1620 48%, #070f16 100%)"
        orb1 = "radial-gradient(circle, rgba(72,240,203,0.26) 0%, rgba(72,240,203,0) 70%)"
        orb2 = "radial-gradient(circle, rgba(56,189,248,0.16) 0%, rgba(56,189,248,0) 72%)"
        grid = "rgba(126,252,224,0.06)"
        bar = "linear-gradient(90deg, #7efce0, #2cc8ae, #38bdf8)"
        pill_bg = "rgba(255,255,255,0.05)"
        pill_border = "rgba(126,252,224,0.22)"
        line1 = "rgba(255,255,255,0.14)"
        line2 = "rgba(72,240,203,0.45)"
        line3 = "rgba(56,189,248,0.38)"
    else:
        bg = "linear-gradient(165deg, #eef8f6 0%, #e0f2ef 52%, #d4ebe8 100%)"
        orb1 = "radial-gradient(circle, rgba(30,194,168,0.22) 0%, rgba(30,194,168,0) 70%)"
        orb2 = "radial-gradient(circle, rgba(14,165,233,0.14) 0%, rgba(14,165,233,0) 72%)"
        grid = "rgba(13,60,74,0.06)"
        bar = "linear-gradient(90deg, #0ea58c, #1ec2a8, #0284c7)"
        pill_bg = "rgba(255,255,255,0.72)"
        pill_border = "rgba(14,116,112,0.18)"
        line1 = "rgba(13,44,58,0.12)"
        line2 = "rgba(14,165,140,0.48)"
        line3 = "rgba(2,132,199,0.42)"

    return f"""<!doctype html><html><head><meta charset="utf-8"><style>
      *{{box-sizing:border-box;margin:0;padding:0}}
      html,body{{width:328px;height:628px;overflow:hidden;background:{bg};position:relative;font-family:"Segoe UI",system-ui,sans-serif}}
      .grid{{position:absolute;inset:0;background-image:linear-gradient({grid} 1px,transparent 1px),linear-gradient(90deg,{grid} 1px,transparent 1px);background-size:28px 28px;mask-image:linear-gradient(180deg,rgba(0,0,0,0.9),rgba(0,0,0,0.15))}}
      .orb1{{position:absolute;width:300px;height:300px;top:-64px;left:-44px;background:{orb1}}}
      .orb2{{position:absolute;width:280px;height:280px;bottom:40px;right:-70px;background:{orb2}}}
      .wrap{{position:relative;z-index:2;height:100%;display:flex;flex-direction:column;align-items:center;justify-content:space-between;padding:54px 28px 42px}}
      .badge{{width:146px;height:146px;filter:drop-shadow(0 18px 28px rgba(4,16,24,0.34))}}
      .badge svg{{width:100%;height:100%;display:block}}
      .card{{width:100%;padding:20px 18px;border-radius:18px;background:{pill_bg};border:1px solid {pill_border};display:flex;flex-direction:column;gap:14px}}
      .spec{{height:12px;border-radius:999px;background:{bar};width:100%}}
      .bars{{display:flex;flex-direction:column;gap:9px}}
      .row{{display:flex;align-items:center;gap:8px}}
      .dot{{width:10px;height:10px;border-radius:50%;flex:none}}
      .track{{flex:1;height:7px;border-radius:999px;background:{line1};overflow:hidden}}
      .fill{{height:100%;border-radius:999px}}
      .accent-line{{width:72px;height:5px;border-radius:999px;background:{bar};opacity:0.9}}
    </style></head><body>
      <div class="grid"></div><div class="orb1"></div><div class="orb2"></div>
      <div class="wrap">
        <div class="badge">{ICON_SVG}</div>
        <div class="card">
          <div class="spec"></div>
          <div class="bars">
            <div class="row"><span class="dot" style="background:#34d399"></span><div class="track"><div class="fill" style="width:76%;background:{line2}"></div></div></div>
            <div class="row"><span class="dot" style="background:#38bdf8"></span><div class="track"><div class="fill" style="width:54%;background:{line3}"></div></div></div>
            <div class="row"><span class="dot" style="background:#a78bfa"></span><div class="track"><div class="fill" style="width:38%;background:rgba(167,139,250,0.55)"></div></div></div>
            <div class="row"><span class="dot" style="background:#fbbf24"></span><div class="track"><div class="fill" style="width:24%;background:rgba(251,191,36,0.55)"></div></div></div>
          </div>
        </div>
        <div class="accent-line"></div>
      </div>
    </body></html>"""


def social_preview_html() -> str:
    return f"""<!doctype html><html><head><meta charset="utf-8"><style>
      *{{box-sizing:border-box;margin:0;padding:0}}
      html,body{{width:1280px;height:640px;overflow:hidden;font-family:"Segoe UI Variable","Segoe UI",system-ui,sans-serif;color:#eef6f8;
        background:radial-gradient(ellipse 80% 90% at 18% 12%, rgba(56,232,198,0.18), transparent 58%),
                   radial-gradient(ellipse 65% 75% at 88% 82%, rgba(56,189,248,0.14), transparent 55%),
                   linear-gradient(145deg, #0b1620 0%, #091119 56%, #060b11 100%);}}
      .grid{{position:absolute;inset:0;background-image:linear-gradient(rgba(126,252,224,0.04) 1px,transparent 1px),linear-gradient(90deg,rgba(126,252,224,0.04) 1px,transparent 1px);background-size:44px 44px}}
      .frame{{position:relative;z-index:2;width:100%;height:100%;padding:56px 68px;display:grid;grid-template-columns:1.18fr 0.82fr;gap:48px;align-items:center}}
      .brand-row{{display:flex;align-items:center;gap:22px;margin-bottom:26px}}
      .icon{{width:92px;height:92px;flex:none;filter:drop-shadow(0 16px 26px rgba(0,0,0,0.45))}}
      .icon svg{{width:100%;height:100%;display:block}}
      .eyebrow{{font-size:15px;font-weight:650;letter-spacing:0.1em;text-transform:uppercase;color:#66f2d5;margin-bottom:6px}}
      h1{{font-size:56px;font-weight:750;letter-spacing:-0.03em;line-height:1.04;color:#f6fbfc}}
      .lead{{font-size:23px;line-height:1.42;color:#b4cbd4;max-width:610px;margin-bottom:30px;font-weight:450}}
      .pills{{display:flex;flex-wrap:wrap;gap:10px;margin-bottom:32px}}
      .pill{{padding:9px 16px;border-radius:999px;font-size:15px;font-weight:600;background:rgba(255,255,255,0.06);border:1px solid rgba(126,252,224,0.22);color:#e4f7f4}}
      .pill.accent{{background:rgba(68,229,196,0.16);border-color:rgba(102,242,213,0.48);color:#8bffea}}
      .meta{{display:flex;align-items:center;gap:22px;font-size:15px;color:#8aa4b0;font-weight:500}}
      .meta span{{display:inline-flex;align-items:center;gap:8px}}
      .meta i{{width:8px;height:8px;border-radius:50%;background:#44e5c4;display:inline-block}}
      .panel{{background:rgba(15,27,38,0.86);border:1px solid rgba(126,252,224,0.18);border-radius:26px;padding:28px;box-shadow:0 28px 64px rgba(0,0,0,0.48);display:flex;flex-direction:column;gap:20px}}
      .panel-top{{display:flex;justify-content:space-between;align-items:baseline;gap:12px}}
      .panel-top b{{font-size:18px;font-weight:680;color:#f2fafb;white-space:nowrap}}
      .panel-top small{{font-size:13px;color:#66f2d5;font-weight:600;white-space:nowrap}}
      .spectrum{{height:18px;border-radius:999px;overflow:hidden;display:flex;gap:3px;background:rgba(255,255,255,0.05);padding:2px}}
      .s1{{width:34%;background:linear-gradient(90deg,#44e5c4,#1ec2a8);border-radius:999px 0 0 999px}}
      .s2{{width:24%;background:#38bdf8}}
      .s3{{width:18%;background:#a78bfa}}
      .s4{{width:14%;background:#fbbf24}}
      .s5{{width:10%;background:#64748b;border-radius:0 999px 999px 0}}
      .rows{{display:flex;flex-direction:column;gap:12px}}
      .item{{display:flex;align-items:center;justify-content:space-between;padding:12px 14px;border-radius:14px;background:rgba(255,255,255,0.04);border:1px solid rgba(255,255,255,0.06)}}
      .item-l{{display:flex;align-items:center;gap:12px}}
      .swatch{{width:12px;height:12px;border-radius:4px}}
      .item-name{{font-size:15.5px;font-weight:600;color:#e7f2f5}}
      .item-sub{{font-size:12.5px;color:#8aa4b0}}
      .item-val{{font-size:15.5px;font-weight:700;color:#f4fbfc;font-variant-numeric:tabular-nums}}
      .panel-foot{{display:flex;justify-content:space-between;align-items:center;padding-top:6px;border-top:1px solid rgba(255,255,255,0.08);font-size:13.5px;color:#8aa4b0}}
      .panel-foot strong{{color:#7efce0;font-weight:650}}
    </style></head><body>
      <div class="grid"></div>
      <div class="frame">
        <div>
          <div class="brand-row">
            <div class="icon">{ICON_SVG}</div>
            <div>
              <div class="eyebrow">Windows 10 / 11 · Open Source</div>
              <h1>Cleanup Studio</h1>
            </div>
          </div>
          <p class="lead">Transparent storage cleanup, fast Disk X-Ray, local AI model radar, 25 update sources, and reversible Quarantine — zero telemetry.</p>
          <div class="pills">
            <span class="pill accent">Disk X-Ray</span>
            <span class="pill">AI Radar</span>
            <span class="pill">Universal Updates</span>
            <span class="pill">53 Reversible Tweaks</span>
            <span class="pill">Reversible Quarantine</span>
          </div>
          <div class="meta">
            <span><i></i>asInvoker · No Admin</span>
            <span><i></i>x64 &amp; ARM64</span>
            <span><i></i>9 Languages · MIT</span>
          </div>
        </div>
        <div class="panel">
          <div class="panel-top">
            <b>Storage &amp; Updates</b>
            <small>Reversible · Offline</small>
          </div>
          <div class="spectrum">
            <div class="s1"></div><div class="s2"></div><div class="s3"></div><div class="s4"></div><div class="s5"></div>
          </div>
          <div class="rows">
            <div class="item">
              <div class="item-l"><span class="swatch" style="background:#34d399"></span><div><div class="item-name">Disk X-Ray</div><div class="item-sub">Parallel NVMe scan &amp; breakdown</div></div></div>
              <div class="item-val">512 GB</div>
            </div>
            <div class="item">
              <div class="item-l"><span class="swatch" style="background:#a78bfa"></span><div><div class="item-name">AI Radar</div><div class="item-sub">Ollama · LM Studio · HuggingFace · ComfyUI</div></div></div>
              <div class="item-val">64 GB</div>
            </div>
            <div class="item">
              <div class="item-l"><span class="swatch" style="background:#38bdf8"></span><div><div class="item-name">Universal Update Center</div><div class="item-sub">WinGet · Windows Update · 20 CLI managers</div></div></div>
              <div class="item-val">25 sources</div>
            </div>
            <div class="item">
              <div class="item-l"><span class="swatch" style="background:#fbbf24"></span><div><div class="item-name">Safe Cleanup &amp; Quarantine</div><div class="item-sub">72 categories · one-click restore</div></div></div>
              <div class="item-val">18.4 GB</div>
            </div>
          </div>
          <div class="panel-foot">
            <span>github.com/youuma1/cleanup-studio</span>
            <strong>Setup · Portable · Lite</strong>
          </div>
        </div>
      </div>
    </body></html>"""


def main() -> int:
    (ROOT / "docs" / "assets").mkdir(parents=True, exist_ok=True)
    (ROOT / "docs" / "media").mkdir(parents=True, exist_ok=True)
    (ROOT / "installer").mkdir(parents=True, exist_ok=True)

    # Sync SVG to docs/assets/icon.svg for GitHub Pages
    shutil.copyfile(ICON_SVG_PATH, ROOT / "docs" / "assets" / "icon.svg")

    with sync_playwright() as p:
        browser = p.chromium.launch(channel="msedge", headless=True)
        try:
            # 1. Multi-layer app.ico (16, 24, 32, 48, 64, 128, 256 px)
            sizes = [16, 24, 32, 48, 64, 128, 256]
            layers: list[tuple[int, bytes]] = []
            page = browser.new_page(viewport={"width": 256, "height": 256}, device_scale_factor=1)
            for sz in sizes:
                svg = SMALL_ICON_SVG if sz <= 24 else ICON_SVG
                page.set_viewport_size({"width": sz, "height": sz})
                page.set_content(
                    f'<!doctype html><html><body style="margin:0;width:{sz}px;height:{sz}px;overflow:hidden;background:transparent">'
                    f'<div style="width:{sz}px;height:{sz}px">{svg}</div></body></html>'
                )
                png = optimize_ico_png(page.screenshot(type="png", omit_background=True))
                layers.append((sz, png))

            ico_bytes = pack_ico(layers)
            ico_path = ROOT / "assets" / "app.ico"
            ico_path.write_bytes(ico_bytes)
            print(f"Generated {ico_path.relative_to(ROOT)} ({len(ico_bytes):,} bytes, {len(layers)} layers: {sizes})")

            # 2. Inno Setup small icons (110x110 transparent, light & dark)
            page.set_viewport_size({"width": 110, "height": 110})
            for name, glow in [("wizard-small-light.png", "rgba(13,44,58,0.16)"), ("wizard-small-dark.png", "rgba(72,240,203,0.22)")]:
                page.set_content(
                    f'<!doctype html><html><body style="margin:0;width:110px;height:110px;display:grid;place-items:center;background:transparent">'
                    f'<div style="width:98px;height:98px;filter:drop-shadow(0 4px 8px {glow})">{ICON_SVG}</div></body></html>'
                )
                out = ROOT / "installer" / name
                out.write_bytes(optimize_png(page.screenshot(type="png", omit_background=True)))
                print(f"Generated {out.relative_to(ROOT)} ({out.stat().st_size:,} bytes)")

            # 3. Inno Setup wizard banners (328x628, light & dark)
            page.set_viewport_size({"width": 328, "height": 628})
            for name, dark in [("wizard-light.png", False), ("wizard-dark.png", True)]:
                page.set_content(wizard_html(dark))
                out = ROOT / "installer" / name
                out.write_bytes(optimize_png(page.screenshot(type="png", omit_background=False)))
                print(f"Generated {out.relative_to(ROOT)} ({out.stat().st_size:,} bytes)")

            # 4. GitHub Social Preview (1280x640)
            page.set_viewport_size({"width": 1280, "height": 640})
            page.set_content(social_preview_html())
            social_png = optimize_png(page.screenshot(type="png", omit_background=False))
            for rel in ["docs/media/social-preview.png", "docs/assets/social-preview.png"]:
                out = ROOT / rel
                out.write_bytes(social_png)
                print(f"Generated {rel} ({len(social_png):,} bytes)")
        finally:
            browser.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())

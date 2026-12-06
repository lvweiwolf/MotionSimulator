# -*- coding: utf-8 -*-
"""重建 MotionSimulator 详细设计文档（HTML + PDF）。

用法：
    python docs/uml/tools/build.py            # 全流程：拼装 → 渲染 SVG → 导出 HTML/PDF
    python docs/uml/tools/build.py --html     # 只导出 HTML（跳过 PDF）

流程：
    1. 拼装 docs/uml/src/*.html（00_head.html 在最前，其余按文件名排序）；
    2. 用无头 Chrome 执行 mermaid，把每段 mmd-src 渲染成内联 SVG；
    3. 剥离 mermaid 运行时与源码标签，得到自包含 HTML；
    4. 用无头 Chrome 打印 PDF（横版页由 CSS @page land 控制）。

依赖：Chrome/Edge（自动探测）、mermaid.min.js（缺失时自动下载到 tools/）。
"""
import os
import re
import subprocess
import sys
import tempfile
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SRC = os.path.join(ROOT, "docs", "uml", "src")
OUTDIR = os.path.join(ROOT, "docs", "uml")
NAME = "MotionSimulator-详细设计-UML版"
MERMAID_VER = "10.9.1"
MERMAID_CDN = "https://cdn.jsdelivr.net/npm/mermaid@%s/dist/mermaid.min.js" % MERMAID_VER

CHROME_CANDIDATES = [
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
]


def find_chrome():
    for p in CHROME_CANDIDATES:
        if os.path.exists(p):
            return p
    raise SystemExit("未找到 Chrome/Edge，请把浏览器路径写入 CHROME_CANDIDATES")


def ensure_mermaid(workdir):
    """把 mermaid.min.js 放到工作目录；本地没有就下载一次。"""
    dst = os.path.join(workdir, "mermaid.min.js")
    if os.path.exists(dst) and os.path.getsize(dst) > 1000000:
        return dst
    cached = os.path.join(HERE, "mermaid.min.js")
    if os.path.exists(cached) and os.path.getsize(cached) > 1000000:
        with open(cached, "rb") as f:
            data = f.read()
    else:
        print("下载 mermaid@%s …" % MERMAID_VER)
        with urllib.request.urlopen(MERMAID_CDN, timeout=120) as r:
            data = r.read()
        with open(cached, "wb") as f:
            f.write(data)
    with open(dst, "wb") as f:
        f.write(data)
    return dst


def assemble(workdir):
    parts = sorted(os.listdir(SRC))
    heads = [p for p in parts if p.startswith("00_head")]
    body = [p for p in parts
            if p.endswith(".html") and not p.startswith("00_head") and not p.startswith("99_")]

    buf = []
    for p in heads:
        with open(os.path.join(SRC, p), encoding="utf-8") as f:
            buf.append(f.read())
    buf.append('</div>\n<div class="page">\n')
    for p in body:
        with open(os.path.join(SRC, p), encoding="utf-8") as f:
            buf.append(f.read())
    buf.append("""
</div>
<script src="mermaid.min.js"></script>
<script>
(async function(){
  const hosts = document.querySelectorAll('.mmd-host');
  mermaid.initialize({startOnLoad:false, securityLevel:'loose', theme:'base',
    fontFamily:'Microsoft YaHei, PingFang SC, sans-serif',
    themeVariables:{
      fontSize:'14px',
      primaryColor:'#e8eff8', primaryTextColor:'#1a1d21', primaryBorderColor:'#1f4f8b',
      lineColor:'#5a6472', secondaryColor:'#eef1f5', tertiaryColor:'#f6f7f9',
      noteBkgColor:'#fdf4e3', noteBorderColor:'#8a5a00',
      actorBkg:'#e8eff8', actorBorder:'#1f4f8b', actorTextColor:'#1a1d21',
      signalColor:'#444b54', signalTextColor:'#1a1d21',
      labelBackground:'#ffffff'
    },
    sequence:{
      actorMargin:34, boxMargin:9, noteMargin:9, messageMargin:22,
      mirrorActors:false, wrap:true, wrapPadding:12,
      diagramMarginX:6, diagramMarginY:6, activationWidth:8
    },
    flowchart:{ nodeSpacing:26, rankSpacing:32, padding:7, curve:'basis' },
    class:{ padding:7 }});
  let ok=0, bad=0;
  for (const h of hosts) {
    const id = h.getAttribute('data-src');
    const srcEl = document.getElementById(id);
    if (!srcEl) { h.textContent='MISSING SRC '+id; bad++; continue; }
    try {
      const r = await mermaid.render('svg_'+id, srcEl.textContent);
      h.innerHTML = r.svg;
      // 页面方向按「缩放比择优」：竖版可用 724x940，横版 1032x560
      const svg = h.querySelector('svg');
      const vb = svg && svg.getAttribute('viewBox');
      if (vb) {
        const p = vb.split(/[\\s,]+/).map(Number);
        if (p[2] && p[3]) {
          const sp = Math.min(724 / p[2], 940 / p[3]);
          const sl = Math.min(1032 / p[2], 560 / p[3]);
          if (sl > sp * 1.04) {
            const fig = h.closest('figure');
            if (fig) fig.classList.add('land');
          }
        }
      }
      ok++;
    } catch(e) {
      h.textContent = 'ERR:' + e.message;
      bad++;
      console.error(id, e.message);
    }
  }
  document.title = 'RENDER ok='+ok+' bad='+bad+' land='+document.querySelectorAll('figure.land').length;
})();
</script>
</body>
</html>
""")

    preview = os.path.join(workdir, "build_preview.html")
    with open(preview, "w", encoding="utf-8") as f:
        f.write("".join(buf))
    print("assembled:", preview, os.path.getsize(preview), "bytes")
    return preview


def render_svg(chrome, workdir, preview):
    """无头 Chrome 跑完 mermaid，dump 出已内联 SVG 的 DOM。"""
    dump = os.path.join(workdir, "_dom.html")
    cmd = [chrome, "--headless=new", "--disable-gpu", "--no-sandbox",
           "--virtual-time-budget=60000", "--dump-dom",
           "file:///" + preview.replace("\\", "/")]
    with open(dump, "w", encoding="utf-8") as f:
        subprocess.run(cmd, stdout=f, stderr=subprocess.DEVNULL, timeout=300)

    with open(dump, encoding="utf-8") as f:
        dom = f.read()
    ok = dom.count("<svg")
    bad = dom.count('aria-roledescription="error"')
    m = re.search(r"<title>([^<]*)</title>", dom)
    print("render:", ok, "svg,", bad, "error;", m.group(1) if m else "")
    if bad:
        # 渲染失败时把出错的图源码位置吐出来，便于定位
        for mm in re.finditer(r'<text class="error-text">([^<]*)</text>', dom):
            print("  mermaid error:", mm.group(1)[:200])
        raise SystemExit("mermaid 渲染失败，先修 src/*.html 里的语法")
    return dom


def finalize(dom, make_pdf=True):
    src = dom
    src = re.sub(r'<script\s+src="[^"]*mermaid\.min\.js"\s*>\s*</script>', "", src)
    src = re.sub(r"<script>\s*\(async function\(\)\{.*?\}\)\(\);\s*</script>", "", src, flags=re.S)
    src = re.sub(r'<script type="text/plain" class="mmd-src"[^>]*>.*?</script>', "", src, flags=re.S)
    src = re.sub(r'<div id="dmmd-[^"]*"[^>]*>\s*</div>', "", src)
    src = re.sub(r'<svg id="dmmd-[^"]*"[^>]*>.*?</svg>', "", src, flags=re.S)
    src = re.sub(r"<title>[^<]*</title>",
                 "<title>MotionSimulator 详细设计（UML 版）</title>", src, count=1)
    src = src.replace('<div class="mmd-host"', '<div class="mmd-host rendered"')

    out_html = os.path.join(OUTDIR, NAME + ".html")
    with open(out_html, "w", encoding="utf-8") as f:
        f.write(src)
    print("html:", out_html, os.path.getsize(out_html), "bytes")

    if not make_pdf:
        return out_html

    chrome = find_chrome()
    pdf = os.path.join(OUTDIR, NAME + ".pdf")
    cmd = [chrome, "--headless=new", "--disable-gpu", "--no-sandbox",
           "--no-pdf-header-footer", "--print-to-pdf-no-header",
           "--virtual-time-budget=30000",
           "--print-to-pdf=" + pdf,
           "file:///" + out_html.replace("\\", "/")]
    subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=300)
    if not os.path.exists(pdf):
        raise SystemExit("PDF 生成失败：" + pdf)
    print("pdf:", pdf, os.path.getsize(pdf), "bytes")
    return out_html


def main():
    chrome = find_chrome()
    workdir = tempfile.mkdtemp(prefix="motiondoc-")
    ensure_mermaid(workdir)
    preview = assemble(workdir)
    dom = render_svg(chrome, workdir, preview)
    finalize(dom, make_pdf="--html" not in sys.argv)


if __name__ == "__main__":
    main()

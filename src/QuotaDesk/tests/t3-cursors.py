"""Offline two-session fixture with real Chromium geometry. Run with Python and Playwright."""
from pathlib import Path
from playwright.sync_api import sync_playwright, expect

scripts = Path(__file__).resolve().parents[1] / "assets/t3"
workspace = (scripts / "workspace.js").read_text()
live = (scripts / "live-view.js").read_text()
origin = "https://example.test"
html = """<!doctype html><style>
body {margin:0} main {display:flex;height:100vh} section {width:600px}
[data-server-browser-surface] {position:relative;width:480px;height:300px;overflow:hidden}
canvas {width:480px;height:300px;object-fit:contain}
[data-agent-browser-cursor]{position:absolute;left:0;top:0;transform:translate3d(240px,150px,0);opacity:1}
</style><main><div data-chat-column></div>
<section data-preview-panel-mode="inline" data-preview-panel-maximized="false">
<div data-right-panel-tabbar>Preview</div>""" + "".join(
    f'<div data-preview-view data-thread-key="test-thread-{n}"><div data-server-browser-surface="browser-{n}">'
    '<canvas width="960" height="540"></canvas><div data-agent-browser-cursor aria-hidden="true">'
    '<svg width="20" height="20"></svg></div></div></div>' for n in (1,2)
) + "</section></main>"

with sync_playwright() as pw:
    browser = pw.chromium.launch(channel="chrome")
    page = browser.new_page()
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.route("**/*", lambda r: r.fulfill(content_type="text/html", body=html))
    page.add_init_script(workspace)
    page.add_init_script("""const paint=CanvasRenderingContext2D.prototype.fillText;
      window.drawn=[];CanvasRenderingContext2D.prototype.fillText=function(...args){
        window.drawn.push({label:args[0],ink:this.fillStyle,top:args[2]});paint.apply(this,args)};""")
    page.goto(origin + "/thread-1")

    def capture(key=None):
        return page.evaluate("a=>{window.drawn=[];const result=(" + live +
                             ")(...a);return result&&{...result,drawn:window.drawn}}", [origin,key,""])

    names = page.locator("[data-qd-names] input")
    marks = page.locator("[data-qd-agent]")
    expect(marks).to_have_count(2)
    expect(names).to_have_count(2)
    first, second = marks.all()
    a,b = [m.get_attribute("data-qd-agent") for m in [first,second]]
    assert a!=b and a.startswith("Sessão") and b.startswith("Sessão")
    assert "test-thread" not in a + b
    assert first.evaluate("e=>getComputedStyle(e).pointerEvents") == "none"
    assert first.evaluate("e=>getComputedStyle(e.querySelector('svg')).color") != second.evaluate(
        "e=>getComputedStyle(e.querySelector('svg')).color")
    frame=capture()
    key=frame["key"]
    assert [r["label"] for r in frame["drawn"]]==[a]
    names.first.fill("Revisão")
    names.first.press("Enter")
    renamed="Revisão · " + a.split(" · ")[1]
    expect(first).to_have_attribute("data-qd-agent",renamed)
    assert capture(key)["drawn"][0]["label"]==renamed
    assert capture(key)["drawn"][0]["ink"]==frame["drawn"][0]["ink"]
    page.reload()
    expect(names.first).to_have_value("Revisão")
    expect(names.last).to_have_value("")
    assert capture(key)["drawn"][0]["label"]==renamed
    first.evaluate("el=>el.style.transform='translate3d(477px,280px,0)'")
    expect(first).to_have_attribute("data-qd-left","")
    expect(first).to_have_attribute("data-qd-above","")
    before=capture(key)
    first.evaluate("el=>el.appendChild(document.createElement('span')).className='animate-status-ping'")
    assert capture(key)["frame"]!=before["frame"]
    first.evaluate("el=>el.style.opacity='0'")
    assert not capture(key)["drawn"]
    first.evaluate("""el=>{el.style.opacity='1';el.dataset.agentId='a';el.dataset.agentName='Ana';
       const other=el.cloneNode(true);other.dataset.agentId='b';other.dataset.agentName='Lia';el.after(other)}""")
    expect(marks).to_have_count(3)
    expect(names).to_have_count(3)
    labels=capture(key)["drawn"]
    assert [r["label"].split(" · ")[0] for r in labels]==["Ana","Lia"]
    assert labels[0]["top"]!=labels[1]["top"]
    assert labels[0]["ink"]!=labels[1]["ink"]
    page.evaluate("document.querySelector('[data-thread-key]').dataset.threadKey='replacement'")
    assert capture(key) is None
    page.evaluate("document.querySelectorAll('[data-server-browser-surface]').forEach(e=>e.remove())")
    expect(names).to_have_count(0)
    assert capture() is None and errors==[],errors
    browser.close()
    print("T3 cursors OK · sessions, aliases, colors, click, edges, hidden, multiple agents, pin, cleanup")

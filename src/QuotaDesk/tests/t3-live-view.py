"""Offline Chrome fixture, no T3 sessions or external requests."""
from pathlib import Path
from playwright.sync_api import sync_playwright

script = (Path(__file__).resolve().parents[1] / 'assets/t3/live-view.js').read_text()
with sync_playwright() as pw:
    browser = pw.chromium.launch(channel='chrome')
    page = browser.new_page()
    page.route('**/*', lambda route: route.fulfill(content_type='text/html', body="""
      <canvas width="100"></canvas>
      <div data-server-browser-surface="one" style="position:relative">
        <canvas width="1920" height="1080" style="width:800px;height:600px;object-fit:contain"></canvas>
        <div data-agent-browser-cursor style="position:absolute;left:400px;top:300px"></div>
      </div>"""))
    origin = 'https://mock.example.ts.net'
    page.goto(origin + '/thread-a')

    def capture(key=None, url=origin):
        return page.evaluate('args => (' + script + ')(...args)', [url, key, 'Codex'])

    assert not capture(url='https://other.example.ts.net')
    first = capture()
    assert first['frame'].startswith('data:image/jpeg;base64,')
    assert page.evaluate("""async data => {
        const img = new Image(); img.src = data; await img.decode();
        const c = document.createElement('canvas'); c.width = 960; c.height = 540;
        const ctx = c.getContext('2d'); ctx.drawImage(img,0,0);
        return img.width === 960 && img.height === 540 && ctx.getImageData(488,270,1,1).data[1]>100;
    }""", first['frame'])
    page.evaluate("document.querySelector('div div').appendChild(document.createElement('span')).className='animate-status-ping'")
    assert capture(first['key'])['frame'] != first['frame']
    page.evaluate("document.body.dataset.previewView='';document.body.dataset.threadKey='thread-b'")
    assert not capture(first['key'])
    page.evaluate("delete document.body.dataset.threadKey;history.replaceState({},'', '/thread-b')")
    assert not capture(first['key'])
    page.evaluate("history.replaceState({},'', '/thread-a');document.querySelector('div').dataset.serverBrowserSurface='two'")
    assert not capture(first['key'])
    page.evaluate("document.querySelector('div').appendChild(document.createElement('embed'))")
    assert not capture()
    page.evaluate("document.querySelector('div').remove()")
    assert not capture()
    browser.close()
    print('Live View OK')

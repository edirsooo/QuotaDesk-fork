"""Offline replica of the layout contracts in T3 0.1.16. No real profiles or network."""
from pathlib import Path
from playwright.sync_api import sync_playwright, expect

source = (Path(__file__).resolve().parents[1]/'assets/t3/workspace.js').read_text()
html = """<!doctype html><style>
*{box-sizing:border-box} body{margin:0;background:#14171b;color:white}
.flex{display:flex;min-height:0;min-width:0}.grow{flex:1}.col{flex-direction:column}
[data-right-panel-tabbar],textarea{padding:10px} [data-chat-column]{justify-content:end}
</style><div data-slot="sidebar-wrapper" class="flex" style="height:100vh">
<aside data-slot="sidebar-gap" style="width:255px">Projetos</aside>
<main class="grow flex" style="overflow:hidden;position:relative">
<div data-chat-column class="grow col flex"><textarea placeholder="Mensagem"></textarea></div>
<section data-preview-panel-mode="inline" data-preview-panel-maximized="false" class="flex col"
 style="height:100%;width:450px;position:relative;flex-shrink:0">
<div role="separator" style="position:absolute"></div>
<div class="flex" style="height:100%"><div class="flex col" style="width:449px;height:100%">
<div data-right-panel-tabbar>Prévia</div>
<div data-right-panel-surface-content class="flex col grow">
<div data-preview-view class="grow" style="background:#274053"></div></div>
</div></div></section></main></div>"""
with sync_playwright() as pw:
    browser = pw.chromium.launch(channel='chrome')
    page = browser.new_page(viewport={'width':1070,'height':1232})
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.route('**/*', lambda r: r.fulfill(content_type='text/html',body=html))
    page.add_init_script(source)
    page.goto('https://example.test/one')
    toolbar=page.locator('[data-qd-toolbar]')
    chat=page.locator('textarea')
    panel=page.locator('[data-preview-view]')
    root=page.locator('main')
    divider=page.locator('[data-qd-divider]')
    expect(toolbar).to_have_count(1)
    expect(divider).to_be_visible()
    chat.fill('rascunho')
    def box(node): return node.bounding_box()
    def stacked():
        assert box(panel)['width'] == box(chat)['width']
        assert box(chat)['y'] > box(panel)['y'] + box(panel)['height']
    stacked()
    old=box(panel)['height']
    divider.press('ArrowDown')
    page.wait_for_function('(h)=>document.querySelector("[data-preview-view]").clientHeight > h',arg=old)
    toolbar.get_by_text('Foco + chat').click()
    expect(root).to_have_attribute('data-qd-focus','')
    assert box(panel)['width']==1070
    stacked()
    chat.press('Escape')
    expect(page.locator('[data-qd-focus]')).to_have_count(0)
    expect(chat).to_have_value('rascunho')
    page.set_viewport_size({'width':1600,'height':850})
    expect(divider).to_be_hidden()
    assert box(panel)['x'] > box(chat)['x']
    toolbar.get_by_text('Em cima').click()
    stacked()
    page.reload()
    expect(divider).to_be_visible()
    stacked()
    page.evaluate('document.querySelector("section").dataset.previewPanelMaximized="true"')
    expect(toolbar).to_have_count(0)
    page.evaluate('document.querySelector("section").dataset.previewPanelMaximized="false"')
    expect(toolbar).to_have_count(1)
    page.evaluate('document.querySelector("[data-preview-view]").remove()')
    # Empty picker, then files and other surfaces without any browser.
    content=page.locator('[data-right-panel-surface-content]')
    panel=content
    chat.fill('continuar lendo')
    for name in ['Abrir uma superfície','privacidade.html','PDF','Imagem','Terminal','Diff',
                 'Pull request','Itens vinculados','Dispositivo','Subagentes','Chat paralelo']:
        content.evaluate("""(e,name)=>{
          const child=document.createElement('div');
          child.textContent=name; child.style.overflow='auto'; child.style.flex='1';
          child.appendChild(document.createElement('div')).style.height='2000px';
          e.replaceChildren(child);
        }""",name)
        expect(toolbar).to_have_count(1)
        stacked()
        expect(chat).to_have_value('continuar lendo')
    content.evaluate("""e=>{
      const doc=document.createElement('iframe');
      doc.title='privacidade.html';
      doc.srcdoc='<h1>Privacidade</h1><article style="height:3000px">Documento</article>';
      doc.style='flex:1;border:0;width:100%;min-height:0';
      e.replaceChildren(doc);
    }""")
    document=page.frame_locator('iframe')
    expect(document.locator('h1')).to_have_text('Privacidade')
    expect(document.locator('[data-qd-toolbar]')).to_have_count(0)
    document.locator('article').evaluate('e=>e.ownerDocument.defaultView.scrollTo(0,300)')
    toolbar.get_by_text('Embaixo').click()
    assert document.locator('article').evaluate('e=>e.ownerDocument.defaultView.scrollY') == 300
    expect(chat).to_have_value('continuar lendo')
    expect(root).to_have_attribute('data-qd-below','')
    assert box(chat)['y']+box(chat)['height'] <= box(divider)['y'] < box(panel)['y']
    old=box(panel)['height']
    divider.press('ArrowUp')
    assert box(panel)['height'] > old
    y=box(divider)['y']+5
    page.mouse.move(box(divider)['x']+20,y)
    page.mouse.down()
    page.mouse.move(box(divider)['x']+20,y+65)
    page.mouse.up()
    assert box(panel)['height'] < old
    page.reload()
    expect(root).to_have_attribute('data-qd-below','')
    page.evaluate('document.querySelector("[data-preview-view]").remove()')
    toolbar.get_by_text('Ao lado').click()
    assert box(panel)['x'] > box(chat)['x']
    toolbar.get_by_text('Auto').click()
    page.set_viewport_size({'width':810,'height':1190})
    expect(divider).to_be_visible()
    stacked()
    toolbar.get_by_text('Foco + chat').click()
    expect(root).to_have_attribute('data-qd-focus','')
    chat.press('Escape')
    page.evaluate("document.querySelector('section').remove()")
    expect(toolbar).to_have_count(0)
    expect(page.locator('[data-qd-stack],[data-qd-below],[data-qd-focus]')).to_have_count(0)
    assert not errors, errors
    browser.close()
    print('Workspace OK: portrait, landscape, split, focus, draft, persistence, native maximize, picker, files, other surfaces, below, drag and cleanup')

'use strict';
const one = selector => document.querySelector(selector);
const all = selector => [...document.querySelectorAll(selector)];
const reduced = matchMedia('(prefers-reduced-motion: reduce)');
const actors = all('[data-atriz]');
const pause = one('.pausa');
const frames = [
  [0,0,2,2,2,2,0,0,2,2,2,2,0,0,0,2],
  [0,0,0,0,1,1,3,4,3,4,3,4,1,1,0,0],
  [0,2,3,2,0,2,3,2,4,0,2,3,2,0,1,1],
  [0,0,2,2,0,0,2,2,3,0,2,2,0,0,2,2]
];
const suffix = ['', '-oi', '-2', '-3', '-4'];
let stopped = reduced.matches;
let visible = true;
let frame = 0;
let clock;
function paint(actor, i) {
  const image = actor.querySelector('img');
  const pose = actor.getAttribute('aria-pressed') === 'true' ? 1 : frames[i][frame % frames[i].length];
  const source = 'assets/' + actor.dataset.atriz + suffix[pose] + '.webp';
  if (image.getAttribute('src') !== source) image.src = source;
}
function motion() {
  clearInterval(clock);
  pause.setAttribute('aria-label', stopped ? 'Animar personagens' : 'Pausar animações');
  pause.querySelector('path').setAttribute('d',stopped ? 'M6 4v16l14-8Z' : 'M8 5v14M16 5v14');
  if (stopped || document.hidden || !visible) return;
  clock = setInterval(() => {
    frame++;
    actors.forEach(paint);
  }, 220);
}
actors.forEach(actor => actor.onclick = () => {
  const on = actor.getAttribute('aria-pressed') !== 'true';
  actors.forEach(button => button.setAttribute('aria-pressed',button === actor && on));
  actors.forEach(paint);
});
pause.onclick = () => {stopped = !stopped; motion()};
document.addEventListener('visibilitychange',motion);
reduced.addEventListener('change', () => {stopped = reduced.matches; motion()});
new IntersectionObserver(([entry]) => {visible = entry.isIntersecting; motion()}).observe(one('.elenco'));
const screen = one('.janela img');
const info = document.createElement('p');
info.className = 'mobileInfo';
info.setAttribute('aria-live','polite');
one('.escolha').append(info);
const tabs = all('[data-tela]');
info.textContent = tabs[0].querySelector('span').textContent;
const legends = {
  escritorio: screen.alt,
  moderno:'Seis cartões no painel Moderno, com cotas das ferramentas, rotina e computador',
  central:'Janela da Central no Windows com as abas do T3 Code e do Habblaud e os cartões no rodapé',
  habblaud:'Agentes do Habblaud distribuídos pelas salas, com filtros de conta e máquina',
  desktop:'Painel nativo do Mac com os cartões Codex, Claude Code, Antigravity e Computador'
};
tabs.forEach(tab => tab.onclick = () => {
  const name = tab.dataset.tela;
  tabs.forEach(x => x.setAttribute('aria-pressed', x === tab));
  info.textContent = tab.querySelector('span').textContent;
  screen.src = 'assets/' + name + '.webp';
  screen.alt = legends[name];
  screen.removeAttribute('width');
  screen.removeAttribute('height');
});
const modal = one('dialog');
one('.janela').onclick = () => {
  const pic = modal.querySelector('img');
  pic.src = screen.src;
  pic.alt = screen.alt;
  modal.classList.remove('ampliado');
  modal.showModal();
  pic.onclick = () => modal.classList.toggle('ampliado');
};
modal.addEventListener('click', e => {if(e.target === modal) modal.close()});
const player = one('video');
const error = one('.projecao p');
const formats = all('[data-formato]');
const chapters = all('[data-tempo]');
function start() {
  player.play().catch(() => {if(player.error) error.hidden = false});
}
function choose(button) {
  if(button.getAttribute('aria-pressed') === 'true') return;
  const name = button.dataset.formato;
  const t = player.currentTime;
  const playing = !player.paused;
  const old = player.textTracks[0]?.mode;
  formats.forEach(b => b.setAttribute('aria-pressed', b === button));
  player.pause();
  player.classList.toggle('retrato',name === 'vertical');
  player.width = name === 'vertical' ? 720 : 1280;
  player.height = name === 'vertical' ? 1280 : 720;
  player.poster = 'assets/capa-'+name+'.webp';
  player.src = 'assets/'+name+'.mp4';
  error.querySelector('a').href = player.src;
  error.hidden = true;
  if (t > 0) player.currentTime = t;
  if (old && player.textTracks[0]) player.textTracks[0].mode = old;
  if (playing) start();
}
formats.forEach(b => b.onclick = () => choose(b));
if (matchMedia('(max-width:600px)').matches) choose(formats[1]);
player.onerror = () => {error.hidden = false};
player.ontimeupdate = () => {
  const now = chapters.filter(b => +b.dataset.tempo <= player.currentTime).pop();
  chapters.forEach(b => b.classList.toggle('atual', b === now));
};
chapters.forEach(b => b.onclick = () => {
  player.currentTime = Number(b.dataset.tempo);
  start();
  player.scrollIntoView({block:'center'});
});
one('.assistir').onclick = () => {start()};
const counter = one('[data-count]');
const digits = counter.textContent;
const animateDuration = new IntersectionObserver(([entry]) => {
  if(!entry.isIntersecting || reduced.matches) return;
  animateDuration.disconnect();
  counter.setAttribute('aria-label',digits);
  counter.style.cssText='display:inline-flex;vertical-align:bottom;font-variant-numeric:tabular-nums;height:1.55em;overflow:hidden';
  counter.textContent='';
  for (const [idx, d] of [...digits].entries()) {
    const strip = document.createElement('span');
    strip.setAttribute('aria-hidden','true');
    strip.style.cssText='display:block;line-height:1.55em;white-space:pre;text-align:center';
    strip.textContent = Array.from({length:11+idx*10},(_,i)=>(+d+i)%10).join('\n');
    counter.append(strip);
    strip.animate([{transform:'translateY(0)'},{transform:'translateY(-'+(10+10*idx)*1.55+'em)'}],{duration:1050+idx*240,easing:'cubic-bezier(.3,.1,.15,1)'});
  }
});
animateDuration.observe(counter);

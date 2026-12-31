// Restricted to the official top-level Dot conversation. The website owns
// authentication, messages, file uploads, audio, and the WebRTC connection.
(() => {
  const trusted = () => window === window.top && location.origin === 'https://chatgpt.com' &&
      /^\/dots(?:\/|$)/.test(location.pathname);
  if (!trusted()) return false;
  if (window.__betterMonitorDot) return true;

  const sheet = new CSSStyleSheet();
  sheet.replaceSync([
    'html[data-bm-dot], html[data-bm-dot] body, html[data-bm-dot] :is(main[data-app-shell-main-surface],.messaging-root,.thread-pane) { background:transparent!important }',
    'html[data-bm-dot] .messages-scroll { scrollbar-width:thin; scrollbar-color:#ffffff36 transparent }',
    // Keep the site's layout, selection, timestamps, attachments and actions.
    // Scope the new surfaces to text bubbles within the conversation only.
    'html[data-bm-dot] .messages-scroll .message-row .message-bubble:has(.message-text) { background:rgba(38,40,45,.84)!important; color:#f2f3f5!important; border-radius:17px 17px 17px 6px!important; padding:10px 14px!important; box-shadow:inset 0 0 0 1px #ffffff12,0 2px 6px #0000000d!important }',
    'html[data-bm-dot] .messages-scroll .message-row.self .message-bubble:has(.message-text) { background:rgba(68,77,93,.83)!important; border-radius:17px 17px 6px 17px!important; box-shadow:inset 0 0 0 1px #ffffff1a,0 2px 6px #00000012!important }',
    'html[data-bm-dot] .messages-scroll .message-text { color:#f5f6f8!important; font-size:15px!important; line-height:22px!important; text-shadow:none!important }',
    'html[data-bm-dot] [data-dot-composer] { color-scheme:dark }',
    'html[data-bm-dot] [data-dot-composer] [contenteditable=true] { caret-color:#cadbff }'
  ].join('\n'));
  document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];

  const visible = el => !!(el && el.isConnected && el.getClientRects().length && el.offsetWidth && el.offsetHeight &&
    getComputedStyle(el).visibility !== 'hidden');
  const enabled = el => visible(el) && !el.disabled && el.getAttribute('aria-disabled') !== 'true';
  const label = el => (el.getAttribute('aria-label') || el.title || el.dataset.testid || '').trim();
  const matches = {
    start: /^(start (?:a )?(?:voice )?call|call(?: dot)?|call your dot|start[-_]call|позвонить|начать (?:голосовой )?(?:звонок|вызов))$/i,
    end: /^(end (?:the )?(?:voice )?call|hang ?up|leave (?:the )?call|disconnect(?: call)?|end[-_]call|завершить (?:звонок|вызов)|отключиться)$/i,
    mute: /^(mute(?: mic(?:rophone)?)?|turn off mic(?:rophone)?|выключить микрофон|отключить микрофон)$/i,
    unmute: /^(unmute(?: mic(?:rophone)?)?|turn on mic(?:rophone)?|включить микрофон)$/i,
    send: /^(send(?: message)?|send-button|отправить(?: сообщение)?)$/i,
    attach: /^(add files and more|attach files|add files|добавить файлы.*|прикрепить файлы)$/i,
    dictate: /^(dictate|dictation|диктовать|диктовка)$/i
  };
  function unique(list) { return list.length === 1 ? list[0] : null; }
  function editor() {
    return unique([...document.querySelectorAll('[data-dot-composer] [contenteditable=true],[data-dot-composer] textarea')].filter(visible));
  }
  function profile() {
    return unique([...document.querySelectorAll('[data-orbit-profile-trigger]')].filter(visible));
  }
  function controls() {
    const found = {};
    for (const el of document.querySelectorAll('button[aria-label],button[title],button[data-testid],[role=button][aria-label]')) {
      if (el.closest('article,[data-message-id],[data-message-author-role],nav,[role=navigation],[data-dot-composer],.messages-scroll')) continue;
      const name = label(el);
      for (const key of ['start','end','mute','unmute']) {
        if (matches[key].test(name) && (key !== 'start' || el.closest('header')) && enabled(el))
          found[key] = key in found ? null : el;
      }
    }
    return found;
  }
  const inComposer = (composer, action) => composer && unique([...composer.querySelectorAll('button')]
    .filter(el => visible(el) && matches[action].test(label(el))));
  const hasModal = () => [...document.querySelectorAll('[role=dialog],[role=alertdialog]')].some(visible);
  const empty = el => !(el.tagName === 'TEXTAREA' ? el.value : el.textContent || '').trim();
  const dictating = c => !!(c && [...c.querySelectorAll('button')].some(el => visible(el) &&
    /^(?:stop|cancel|finish|confirm) (?:voice )?(?:dictation|recording)|^(?:завершить|остановить|отменить) (?:диктовку|запись)/i.test(label(el))));
  const hasAttachment = c => !c || !!c.querySelector(
      'img,video,audio,[role=progressbar],[aria-busy=true],[data-testid*=attachment],[data-testid*=upload],[data-file-id]') ||
      [...c.querySelectorAll('input[type=file]')].some(el => el.files.length);
  const canRest = (input, buttons) => {
    if (!input || !buttons.start || buttons.end || buttons.mute || buttons.unmute || hasModal()) return false;
    const c = input.closest('[data-dot-composer]');
    const send = inComposer(c, 'send');
    return !!(send && !enabled(send) && enabled(inComposer(c, 'dictate')) && empty(input) &&
      !hasAttachment(c));
  };

  // The page exposes an animated CSS sheet. Copy only its idle row at the
  // native view's resolution. No account data, signed URL or transcript is saved.
  let appearance, pending = false, tries = 0;
  function sample(face) {
    if (pending || appearance || tries >= 3 || !face) return;
    const pet = face.parentElement.querySelector('[data-codex-pet-id]');
    const name = (face.parentElement.innerText || '').trim();
    if (!pet || !name || name.length > 40 || /[\u0000-\u001f]/.test(name)) return;
    const style = getComputedStyle(pet);
    const match = style.backgroundImage.match(/^url\(["']?(.*?)["']?\)$/);
    const size = style.backgroundSize.match(/^(\d+)%\s+(\d+)%$/);
    if (!match || !size) return;
    const cols = Number(size[1]) / 100, rows = Number(size[2]) / 100;
    if (!Number.isInteger(cols) || !Number.isInteger(rows) || cols < 1 || cols > 12 || rows < 1 || rows > 32) return;
    const url = new URL(match[1], location.href);
    if (url.protocol !== 'https:' || !/(\.oaiusercontent\.com|\.oaistatic\.com|^chatgpt\.com)$/.test(url.hostname)) return;
    pending = true;
    tries++;
    const image = new Image();
    image.crossOrigin = 'anonymous';
    image.referrerPolicy = 'no-referrer';
    image.onerror = () => { pending = false; };
    image.onload = () => {
      try {
        if (!trusted() || face !== profile() || image.width * image.height > 24000000) return;
        const canvas = document.createElement('canvas'), frames = [];
        canvas.width = 96;
        canvas.height = 104;
        const context = canvas.getContext('2d', { willReadFrequently:true });
        const w = image.width / cols, h = image.height / rows;
        for (let i = 0; i < cols; ++i) {
          context.clearRect(0,0,96,104);
          context.drawImage(image,i*w,0,w,h,0,0,96,104);
          const pixels = context.getImageData(0,0,96,104).data;
          if (!pixels.some((v, k) => k % 4 === 3 && v > 32)) continue;
          let raw = '';
          for (let j = 0; j < pixels.length; j += 4096) raw += String.fromCharCode(...pixels.subarray(j,j+4096));
          frames.push(btoa(raw));
        }
        if (frames.length) appearance = {name, frames};
      } catch { /* A local animation is always available as a fallback. */ }
      finally { pending = false; }
    };
    image.src = url.href;
  }

  // Arm on a deliberate send only. A reply is eligible only after a new self
  // row in the same conversation. Never return history or the outgoing text.
  let watch = null, staged = null, watchSequence = 0;
  const newWatchId = () => `${crypto.randomUUID()}-${++watchSequence}`;
  const rows = () => [...document.querySelectorAll('.messages-scroll .message-row[data-message-id]')];
  function arm() {
    const known = rows();
    watch = {
      path:location.pathname, sentAt:Date.now(), known:new Set(known.map(e=>e.dataset.messageId)),
      last:known.length ? known[known.length-1].dataset.messageId : null
    };
  }
  // Some browser input bypasses WPF. Report a single bit, never keys or text.
  let interacted = false;
  const activity = e => { if (e.isTrusted && trusted()) interacted = true; };
  for (const event of ['pointerdown', 'wheel', 'beforeinput'])
    document.addEventListener(event, activity, {capture:true, passive:true});
  document.addEventListener('keydown', e => {
    activity(e);
    if (trusted() && e.isTrusted && !e.isComposing && e.key === 'Enter' && !e.shiftKey && !e.repeat &&
        e.target.closest('[data-dot-composer]') && enabled(inComposer(e.target.closest('[data-dot-composer]'),'send'))) arm();
  },true);
  document.addEventListener('click', e => {
    const c = e.target.closest('[data-dot-composer]');
    if (trusted() && e.isTrusted && c && e.target.closest('button') && e.target.closest('button') === inComposer(c,'send')) arm();
  },true);
  function finishWatch(interrupted) {
    const unanswered = !watch.delivered;
    watch = null;
    return interrupted && unanswered ? {interrupted:true} : {finished:true};
  }
  // This hint only changes how long a notification stays visible. Every
  // answer, in any language, gets the same chance to receive a follow-up.
  const briefReply = text => /^(?:got it|okay|ok|understood|working on it|i['’]m (?:working on it|checking)|one moment|поняла?|принято|сейчас проверю)[.!… ]*$/i.test(text);
  function replyState(preview) {
    if (!watch) return {};
    const now = Date.now();
    if (location.pathname !== watch.path || now - watch.sentAt >= 180000) return finishWatch(true);
    const idle = watch.delivered ? {following:true} : {waiting:true};
    const items = rows();
    let user;
    if (watch.self) {
      user = items.findIndex(e=>e.dataset.messageId === watch.self);
    } else {
      const after = watch.last ? items.findIndex(e=>e.dataset.messageId === watch.last) : -1;
      user = watch.last && after === -1 ? -1 : items.findIndex((e,i)=>
        i>after && e.classList.contains('self') && !watch.known.has(e.dataset.messageId));
      if (user >= 0) watch.self = items[user].dataset.messageId;
    }
    if (user < 0) {
      // A virtualized transcript can briefly unmount the anchor. Never
      // substitute some other self row or replay history during that gap.
      watch.candidate = null;
      watch.missingSince ??= watch.self ? now : watch.sentAt;
      return now - watch.missingSince >= 20000 ? finishWatch(true) : idle;
    }
    watch.missingSince = null;

    // Prefer the newest substantive response. Once delivered, older rows
    // cannot displace it if the list is re-rendered or an activity row moves.
    let latest;
    const older = [];
    for (let i=user+1; i<items.length; ++i) {
      const row = items[i], id = row.dataset.messageId;
      if (row.classList.contains('self')) return finishWatch(false);
      if (!row.hasAttribute('data-dot-message') || watch.known.has(id) || row.querySelector('[data-activity-inline]')) continue;
      const body = row.querySelector('.message-text');
      const text = body ? body.innerText.trim().replace(/\s+/g,' ') : '';
      if (!text && !row.querySelector('.message-bubble img,video,audio')) continue;
      if (latest) older.push(latest.id);
      latest = {id, text};
    }
    const matches = prior => prior && prior.id === latest.id && prior.text === latest.text;
    if (!latest || matches(watch.delivered)) {
      watch.candidate = null;
      return idle;
    }
    if (!matches(watch.candidate)) {
      watch.candidate = {...latest, since:now};
      return idle;
    }
    if (now - watch.candidate.since < 650) return idle;
    if (!watch.candidate.watchId) {
      watch.candidate.watchId = newWatchId();
      for (const id of older) watch.known.add(id);
      if (watch.delivered && watch.delivered.id !== latest.id) watch.known.add(watch.delivered.id);
    }
    return {answered:true, watchId:watch.candidate.watchId, brief:briefReply(latest.text),
      snippet:preview ? Array.from(latest.text).slice(0,160).join('') : ''};
  }

  // A native submit is a single explicit user gesture. Never replace a draft
  // that ChatGPT already holds or send text that does not match the gesture.
  function stage(input, text) {
    if (!input || !empty(input) || !text || text.length > 32000 || hasModal()) return false;
    input.focus({preventScroll:true});
    if (document.activeElement !== input) return false;
    if (input.tagName === 'TEXTAREA') {
      Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(input, text);
      input.dispatchEvent(new Event('input',{bubbles:true}));
    } else {
      document.execCommand('insertText', false, text);
    }
    return sameText(input, text);
  }
  function sameText(input, text) {
    if (!input || !text) return false;
    const norm = s => s.replace(/\r\n?/g, '\n').trim();
    const current = input.tagName === 'TEXTAREA' ? input.value : input.innerText;
    return typeof current === 'string' && norm(current) === norm(text);
  }

  window.__betterMonitorDot = (action, text) => {
    if (!trusted()) {
      document.documentElement.removeAttribute('data-bm-dot');
      return null;
    }
    const input = editor(), face = profile(), ready = !!(input && face);
    const buttons = controls(), composer = input && input.closest('[data-dot-composer]');
    if (action === 'inspect') {
      document.documentElement.toggleAttribute('data-bm-dot', ready || !!buttons.end);
      if (ready && text?.avatar) sample(face);
      const inputSinceLastCheck = interacted;
      interacted = false;
      return {
        ...replyState(!!text?.preview), ready, start:!!buttons.start, end:!!buttons.end, muted:!!buttons.unmute,
        mute:!!(buttons.mute || buttons.unmute),
        // The text box can be replaced by recording controls while dictating.
        recording:[...document.querySelectorAll('[data-dot-composer]')].some(dictating),
        modal:hasModal(), idle:ready && canRest(input, buttons), inputSinceLastCheck,
        avatar:!!appearance,
        login:!!document.querySelector('[data-testid=login-button],a[href*="/auth/login"]')
      };
    }
    if (action === 'ack') {
      if (typeof text === 'string' && watch?.candidate?.watchId === text) {
        watch.delivered = watch.candidate;
        watch.candidate = null;
        return true;
      }
      return false;
    }
    if (action === 'appearance') {
      const result = appearance;
      appearance = null;
      return result;
    }
    if (action === 'focus' && ready && !hasModal()) { input.focus({preventScroll:true}); return true; }
    if (action === 'stage') {
      const send = inComposer(composer, 'send');
      staged = null;
      if (!ready || !send || enabled(send) || hasAttachment(composer) || !stage(input, text)) return false;
      staged = {input,href:location.href,time:Date.now()};
      return true;
    }
    if (action === 'send' || action === 'attach' || action === 'dictate') {
      const button = inComposer(composer, action);
      if (!ready || hasModal() || !enabled(button) || (action === 'send' && (hasAttachment(composer) || !sameText(input,text)))) return false;
      if (action === 'send') {
        if (!staged || staged.input !== input || staged.href !== location.href || Date.now()-staged.time > 3000) return false;
        staged = null;
        arm();
      }
      button.click();
      return true;
    }
    if (['start','end','mute','unmute'].includes(action) && buttons[action] &&
       (action !== 'start' || (ready && !buttons.end && !hasModal()))) {
      buttons[action].click();
      return true;
    }
    return false;
  };
  return true;
})()

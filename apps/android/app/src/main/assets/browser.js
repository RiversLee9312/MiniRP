(() => {
  if (window.minirp?.waitReady) return 'ready';
  const elements = new Map();
  let counter = 0;
  function snapshot() {
    const lines = [];
    for (const el of document.querySelectorAll('h1,h2,h3,p,a,button,input,textarea,select,[role="button"],[role="link"]')) {
      if (!el.getClientRects().length) continue;
      let ref = el.dataset.minirpRef;
      if (!ref) { ref = 'e' + ++counter; el.dataset.minirpRef = ref; elements.set(ref, el); }
      const label = (el.innerText || el.getAttribute('aria-label') || el.placeholder || '').trim();
      const href = el.tagName === 'A' && /^https?:\/\//i.test(el.href) ? ` — ${el.href}` : '';
      if (label) lines.push(`[${ref}] ${el.tagName.toLowerCase()} ${label}${href}`);
    }
    return {url:location.href,title:document.title,snapshot:lines.join('\n')};
  }
  const observerOptions = {subtree:true,childList:true,characterData:true,attributes:true,
    attributeFilter:['hidden','style','aria-hidden','open']};
  function observeTree(state, root) {
    if (!root || state.observed.has(root)) return;
    state.observed.add(root);
    state.observer.observe(root, observerOptions);
  }
  function observeFrames(state) {
    for (const frame of document.querySelectorAll('iframe')) {
      try {
        const doc = frame.contentDocument;
        if (doc?.documentElement) observeTree(state, doc.documentElement);
      } catch {}
    }
  }
  function frameReady() {
    for (const frame of document.querySelectorAll('iframe')) {
      try {
        const doc = frame.contentDocument;
        if (doc && doc.readyState !== 'complete') return false;
      } catch {}
    }
    return true;
  }
  window.minirp = {
    content: '',
    _wait: null,
    startWait(options = {}) {
      if (!this._wait) {
        const started = performance.now();
        const state = {
          started,
          lastChange: started,
          mutations: 0,
          minObserveMs: Math.max(0, Math.min(15000, Number(options.minObserveMs ?? 2500))),
          quietMs: Math.max(100, Math.min(5000, Number(options.quietMs ?? 500))),
          maxMs: Math.max(1000, Math.min(30000, Number(options.maxMs ?? 6000))),
          observed: new Set(),
          observer: new MutationObserver(records => {
            state.mutations += records.length;
            state.lastChange = performance.now();
          })
        };
        observeTree(state, document.documentElement);
        observeFrames(state);
        this._wait = state;
      }
      return this.waitState();
    },
    waitState() {
      const state = this._wait;
      if (!state) return {stable:false,timed_out:false,elapsed_ms:0,mutations:0,ready_state:document.readyState,frames_ready:false};
      observeFrames(state);
      const now = performance.now();
      const elapsed = now - state.started;
      const ready = document.readyState === 'complete';
      const frames = frameReady();
      const fonts = !document.fonts || document.fonts.status !== 'loading';
      const quiet = now - state.lastChange >= state.quietMs;
      const stable = ready && frames && fonts && elapsed >= state.minObserveMs && quiet;
      const timedOut = !stable && elapsed >= state.maxMs;
      if (!stable && !timedOut) return null;
      state.observer.disconnect();
      this._wait = null;
      return {
        stable,
        timed_out: timedOut,
        elapsed_ms: Math.round(elapsed),
        mutations: state.mutations,
        ready_state: document.readyState,
        frames_ready: frames,
        fonts_ready: fonts,
        min_observe_ms: state.minObserveMs,
        quiet_ms: state.quietMs,
        max_ms: state.maxMs
      };
    },
    async waitReady(options = {}) {
      this.startWait(options);
      while (true) {
        const result = this.waitState();
        if (result) return result;
        await new Promise(resolve => setTimeout(resolve, 100));
      }
    },
    _extract(doc, url) {
      if (typeof Defuddle === 'function') {
        try {
          const result = new Defuddle(doc, {
            url,
            markdown: true,
            useAsync: false,
            fetch: () => Promise.reject(new Error('Local capture does not fetch network resources.'))
          }).parse();
          if (typeof result?.content === 'string' && result.content.replace(/<[^>]*>/g, '').trim()) return result.content;
        } catch {}
      }
      const clone = doc.body.cloneNode(true);
      clone.querySelectorAll('script,style,noscript,template,svg').forEach(el => el.remove());
      clone.querySelectorAll('a[href],img[src]').forEach(el => {
        for (const attr of ['href','src']) if(el.hasAttribute(attr)) {
          try { el.setAttribute(attr,new URL(el.getAttribute(attr),url).href); } catch {}
        }
      });
      return new TurndownService({headingStyle:'atx',codeBlockStyle:'fenced'}).turndown(clone);
    },
    capture(readiness = null) {
      this.content = this._extract(document, location.href);
      const frameErrors = [];
      for (const frame of document.querySelectorAll('iframe')) {
        try {
          const frameDoc = frame.contentDocument;
          if (!frameDoc?.body) throw Error('Frame body is unavailable');
          const frameContent = this._extract(frameDoc, frameDoc.URL || location.href);
          if (frameContent.trim()) this.content += '\n\n' + frameContent;
        } catch { frameErrors.push({url:frame.src, error:'Embedded frame could not be captured; open it separately if relevant'}); }
      }
      const stable = readiness?.stable === true && readiness?.timed_out !== true;
      const completeness = frameErrors.length > 0 ? 'partial' : stable ? 'complete' : 'unknown';
      return {url:location.href,title:document.title,length:this.content.length,frame_errors:frameErrors,
        completeness,readiness:readiness ?? null};
    },
    perform(tool,args) {
      const el = elements.get(args.ref);
      if (tool === 'browser_click') { if(!el) throw Error('Unknown ref; take a snapshot'); el.click(); }
      if (tool === 'browser_type') { if(!el) throw Error('Unknown ref'); el.focus(); const setter=Object.getOwnPropertyDescriptor(el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:HTMLInputElement.prototype,'value').set; setter.call(el,args.text); el.dispatchEvent(new Event('input',{bubbles:true})); el.dispatchEvent(new Event('change',{bubbles:true})); if(args.submit) el.form?.requestSubmit(); }
      if (tool === 'browser_scroll') window.scrollBy(0,args.direction === 'up' ? -750 : 750);
      if (tool === 'browser_press_key') { document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:args.key,bubbles:true})); if(args.key === 'Enter') document.activeElement.form?.requestSubmit(); }
      return snapshot();
    }
  };
  return 'ready';
})();

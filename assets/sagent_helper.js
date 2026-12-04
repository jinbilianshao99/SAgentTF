(function () {
  'use strict';
  try {
    var CFG = __CFG__;
    var old = window.__sagent;
    if (old && old.v === 18) { old.cfg = CFG; return 'ok'; }

    var E = { v: 18, cfg: CFG, _cacheNode: null, _cacheRaw: null, _cacheText: '', _baselineAssistant: null, _baselineAssistantCount: 0, _baselineAssistantText: '', _baselineMainText: '', _lastSentText: '', _lastAssistantSource: 'none' };

    E.all = function (selector, root) {
      if (!selector) return [];
      try { return Array.prototype.slice.call((root || document).querySelectorAll(selector)); }
      catch (e) { return []; }
    };

    E.vis = function (el) {
      if (!el || !el.isConnected) return false;
      var r;
      try { r = el.getBoundingClientRect(); } catch (e) { return false; }
      if (!r || r.width < 2 || r.height < 2) return false;
      var st = window.getComputedStyle(el);
      return st.visibility !== 'hidden' && st.display !== 'none' && parseFloat(st.opacity || '1') > 0.01;
    };

    E.first = function (selector, root) {
      var a = E.all(selector, root);
      for (var i = 0; i < a.length; i++) if (E.vis(a[i])) return a[i];
      return null;
    };

    E.norm = function (s) {
      return String(s || '').replace(/\u00a0/g, ' ').replace(/[\u200b\u200c\u200d\ufeff]/g, '').replace(/\r\n?/g, '\n').replace(/\s+/g, ' ').trim();
    };

    E.input = function () {
      var selectors = [
        '#prompt-textarea[contenteditable="true"]',
        'textarea#prompt-textarea',
        '[data-testid="prompt-textarea"][contenteditable="true"]',
        '[data-testid="prompt-textarea"] textarea',
        'form [contenteditable="true"][role="textbox"]',
        'form textarea',
        '[contenteditable="true"][role="textbox"]'
      ];
      for (var i = 0; i < selectors.length; i++) {
        var el = E.first(selectors[i]);
        if (el) return el;
      }
      var configuredNodes = E.all(E.cfg.input);
      for (var c = 0; c < configuredNodes.length; c++) {
        var configured = configuredNodes[c];
        if (!E.vis(configured)) continue;
        if (/^(TEXTAREA|INPUT)$/i.test(configured.tagName || '') || configured.isContentEditable || configured.getAttribute('role') === 'textbox') return configured;
        var child = E.first('textarea, input, [contenteditable="true"], [role="textbox"]', configured);
        if (child) return child;
      }
      var textareas = E.all('textarea');
      for (var j = 0; j < textareas.length; j++) if (E.vis(textareas[j])) return textareas[j];
      var editables = E.all('[contenteditable="true"]');
      for (var k = 0; k < editables.length; k++) {
        if (E.vis(editables[k]) && (editables[k].getAttribute('role') === 'textbox' || editables[k].closest('form'))) return editables[k];
      }
      return null;
    };

    // contenteditable 的 innerText 会把每个 <p> 段落边界序列化成两个换行，
    // 导致长提示词按“字符数精确校验”时出现稳定的额外字符。这里按 DOM 结构还原：
    // 段落/块元素边界记一个 LF，<br> 记一个 LF，空段落保留为一个空行。
    E.contentEditableText = function (root) {
      function readNode(node) {
        if (!node) return '';
        if (node.nodeType === 3) return node.nodeValue || '';
        if (node.nodeType !== 1) return '';
        var tag = String(node.tagName || '').toUpperCase();
        if (tag === 'BR') return '\n';
        var block = /^(P|DIV|LI|PRE|BLOCKQUOTE|H[1-6])$/.test(tag);
        var onlyPlaceholderBreak = node.childNodes && node.childNodes.length === 1 &&
          node.firstChild && node.firstChild.nodeType === 1 && String(node.firstChild.tagName || '').toUpperCase() === 'BR';
        var value = '';
        if (!onlyPlaceholderBreak) {
          for (var i = 0; i < node.childNodes.length; i++) value += readNode(node.childNodes[i]);
        }
        if (block && value.length > 0 && value.charAt(value.length - 1) !== '\n') value += '\n';
        else if (block && value.length === 0) value = '\n';
        return value;
      }
      var result = '';
      for (var i = 0; i < root.childNodes.length; i++) result += readNode(root.childNodes[i]);
      return result.replace(/\r\n?/g, '\n').replace(/\u00a0/g, ' ').replace(/[\u200b\u200c\u200d\ufeff]/g, '').replace(/\n+$/, '');
    };

    E.inputValue = function () {
      var el = E.input();
      if (!el) return null;
      var tag = String(el.tagName || '').toUpperCase();
      var value;
      if (tag === 'TEXTAREA' || tag === 'INPUT') value = el.value;
      else if (el.isContentEditable) value = E.contentEditableText(el);
      else value = el.innerText || el.textContent || '';
      return String(value || '').replace(/\u00a0/g, ' ').replace(/[\u200b\u200c\u200d\ufeff]/g, '').replace(/\r\n?/g, '\n');
    };

    E.inputState = function () {
      var el = E.input();
      var value = E.inputValue();
      return {
        found: !!el,
        tag: el ? String(el.tagName || '') : '',
        contentEditable: !!(el && el.isContentEditable),
        active: !!(el && (document.activeElement === el || el.contains(document.activeElement))),
        length: value === null ? 0 : value.length,
        empty: value === null ? false : E.norm(value).length === 0,
        value: value === null ? '' : value
      };
    };

    // 聚焦并全选，不直接篡改 React/ProseMirror 管理的 DOM。
    // C# 随后通过 CDP Input.insertText 输入可信键盘文本。
    E.prepareInput = function () {
      var el = E.input();
      if (!el) return { ok: false, reason: '找不到 ChatGPT 输入框' };
      try { el.focus(); } catch (e) {}
      var tag = String(el.tagName || '').toUpperCase();
      try {
        if (tag === 'TEXTAREA' || tag === 'INPUT') {
          el.select();
          if (el.setSelectionRange) el.setSelectionRange(0, String(el.value || '').length);
        } else {
          var range = document.createRange();
          range.selectNodeContents(el);
          var selection = window.getSelection();
          selection.removeAllRanges();
          selection.addRange(range);
        }
      } catch (e2) { return { ok: false, reason: '无法选中输入框内容: ' + String(e2) }; }
      return { ok: true, tag: tag, active: document.activeElement === el || el.contains(document.activeElement) };
    };

    E.inputCompare = function (text) {
      var value = E.inputValue();
      if (value === null) {
        return { found: false, matches: false, expectedLength: String(text || '').length, actualLength: 0,
          containsExpected: false, extraPrefixLength: 0, extraSuffixLength: 0, commonPrefix: 0, commonSuffix: 0 };
      }
      // 只統一換行與瀏覽器的零寬字符，不折疊普通空格，避免破壞代码缩进。
      var a = String(value).replace(/\r\n?/g, '\n').replace(/\u00a0/g, ' ').replace(/[\u200b\u200c\u200d\ufeff]/g, '');
      var b = String(text || '').replace(/\r\n?/g, '\n').replace(/\u00a0/g, ' ').replace(/[\u200b\u200c\u200d\ufeff]/g, '');
      var aa = a.replace(/\n+$/, '');
      var bb = b.replace(/\n+$/, '');
      var matches = a === b || aa === bb;
      var index = a.indexOf(b);
      var extraPrefix = index >= 0 ? index : 0;
      var extraSuffix = index >= 0 ? a.length - index - b.length : 0;
      var prefix = 0;
      var maxPrefix = Math.min(a.length, b.length);
      while (prefix < maxPrefix && a.charAt(prefix) === b.charAt(prefix)) prefix++;
      var suffix = 0;
      while (suffix < a.length - prefix && suffix < b.length - prefix &&
          a.charAt(a.length - 1 - suffix) === b.charAt(b.length - 1 - suffix)) suffix++;
      return {
        found: true,
        matches: matches,
        expectedLength: b.length,
        actualLength: a.length,
        containsExpected: index >= 0,
        extraPrefixLength: extraPrefix,
        extraSuffixLength: extraSuffix,
        commonPrefix: prefix,
        commonSuffix: suffix,
        actualStartsWithExpected: a.indexOf(b) === 0,
        actualEndsWithExpected: b.length <= a.length && a.slice(a.length - b.length) === b
      };
    };

    E.inputMatches = function (text) {
      return E.inputCompare(text).matches;
    };

    E.inputContains = function (text) {
      var value = E.inputValue();
      if (value === null) return false;
      var a = String(value).replace(/\r\n?/g, '\n');
      var b = String(text || '').replace(/\r\n?/g, '\n');
      return a.indexOf(b) >= 0 && a.length <= b.length + 4;
    };

    E.inputEmpty = function () {
      var value = E.inputValue();
      return value !== null && E.norm(value).length === 0;
    };

    E.composer = function () {
      var el = E.input();
      if (!el) return null;
      var form = el.closest('form');
      if (form) return form;
      var p = el;
      for (var i = 0; i < 6 && p; i++, p = p.parentElement) {
        if (p.querySelector && p.querySelector('button[data-testid="send-button"], #composer-submit-button')) return p;
      }
      return el.parentElement || document;
    };

    E.sendButton = function () {
      var root = E.composer();
      var selectors = [
        'button[data-testid="send-button"]',
        '#composer-submit-button',
        'button#composer-submit-button',
        'button[aria-label*="Send"]',
        'button[aria-label*="发送"]',
        'button[title*="Send"]',
        'button[title*="发送"]',
        'button[type="submit"]'
      ];
      for (var i = 0; i < selectors.length; i++) {
        var b = E.first(selectors[i], root);
        if (b && !b.disabled && b.getAttribute('aria-disabled') !== 'true') return b;
      }
      // 部分 ChatGPT 布局把发送按钮放在 form 外的 composer 容器中。
      var all = E.all('button[data-testid*="send"], button[aria-label], button[title]');
      var input = E.input();
      var ir = input ? input.getBoundingClientRect() : null;
      for (var j = 0; j < all.length; j++) {
        var x = all[j];
        if (!E.vis(x) || x.disabled || x.getAttribute('aria-disabled') === 'true') continue;
        var label = ((x.getAttribute('aria-label') || '') + ' ' + (x.getAttribute('title') || '') + ' ' + (x.getAttribute('data-testid') || '')).toLowerCase();
        if (!/(send|submit|发送)/i.test(label)) continue;
        if (ir) {
          var r = x.getBoundingClientRect();
          if (r.top < ir.top - 80 || r.top > ir.bottom + 100 || r.left < ir.left - 40) continue;
        }
        return x;
      }
      return null;
    };

    E.sendPoint = function () {
      var b = E.sendButton();
      if (!b) return { found: false, label: '' };
      try { b.scrollIntoView({ block: 'nearest', inline: 'nearest' }); } catch (e) {}
      var r = b.getBoundingClientRect();
      if (r.bottom < 0 || r.right < 0 || r.top > window.innerHeight || r.left > window.innerWidth) return { found: false, label: '' };
      return {
        found: true,
        x: r.left + r.width / 2,
        y: r.top + r.height / 2,
        label: ((b.getAttribute('aria-label') || '') + ' ' + (b.getAttribute('title') || '') + ' ' + (b.getAttribute('data-testid') || '')).trim(),
        disabled: !!b.disabled || b.getAttribute('aria-disabled') === 'true'
      };
    };

    E.messageNodes = function () {
      var nodes = E.all('[data-message-author-role="user"], [data-message-author-role="assistant"]');
      if (nodes.length) return nodes;
      nodes = E.all('[data-user-message-bubble], [data-chatgpt-assistant-response]');
      if (nodes.length) return nodes;
      return E.all('article[data-testid^="conversation-turn"], div[data-testid^="conversation-turn"]');
    };

    E.userMessages = function () {
      var a = E.all('[data-message-author-role="user"]');
      if (a.length) return a;
      a = E.all('[data-user-message-bubble]');
      if (a.length) return a;
      var turns = E.all('article[data-testid^="conversation-turn"], div[data-testid^="conversation-turn"]');
      var out = [];
      for (var i = 0; i < turns.length; i++) {
        if (!turns[i].querySelector('[data-message-author-role="assistant"], .markdown, .prose')) out.push(turns[i]);
      }
      return out;
    };

    // 消息节点不一定自身有可见矩形（某些布局使用 display:contents），
    // 因此语义消息节点不能直接复用按钮/输入框使用的 E.vis()。
    E.messageVisible = function (el) {
      if (!el || !el.isConnected) return false;
      var p = el;
      var depth = 0;
      while (p && depth < 8) {
        if (p.nodeType === 1) {
          var st = window.getComputedStyle(p);
          if (st.display === 'none' || st.visibility === 'hidden' || parseFloat(st.opacity || '1') <= 0.01) return false;
          if (p.matches && p.matches('nav, aside, header, footer')) return false;
          if (p.matches && p.matches('main, [role="main"]')) break;
        }
        p = p.parentElement;
        depth++;
      }
      var raw = String(el.innerText || el.textContent || '').trim();
      if (!raw) return false;
      var r = el.getBoundingClientRect();
      if (r && (r.width > 0 || r.height > 0)) return true;
      // display:contents/虚拟容器可能没有自身矩形，但文本节点仍属于可见主区域。
      return !!(el.closest('main, [role="main"]'));
    };

    E.isSentUserText = function (node) {
      if (!node || !E._lastSentText) return false;
      var body = E.norm(node.innerText || node.textContent || '');
      var sent = E.norm(E._lastSentText);
      if (!body || !sent) return false;
      return body === sent || (sent.length > 80 && body.indexOf(sent.slice(0, 80)) >= 0) || (body.length > 80 && sent.indexOf(body.slice(0, 80)) >= 0);
    };

    E.assistantMessages = function () {
      var a = E.all('main [data-message-author-role="assistant"], [role="main"] [data-message-author-role="assistant"], [data-message-author-role="assistant"]');
      if (a.length) {
        var out = [];
        for (var i = 0; i < a.length; i++) {
          var nested = false;
          var p = a[i].parentElement;
          while (p) {
            if (p.matches && p.matches('[data-message-author-role="assistant"]')) { nested = true; break; }
            p = p.parentElement;
          }
          if (!nested && E.messageVisible(a[i])) out.push(a[i]);
        }
        if (out.length) { E._lastAssistantSource = 'data-message-author-role'; return out; }
      }

      a = E.all('[data-chatgpt-assistant-response]');
      if (a.length) {
        var tagged = a.filter(E.messageVisible);
        if (tagged.length) { E._lastAssistantSource = 'data-chatgpt-assistant-response'; return tagged; }
      }

      // 兼容结构化 turn 容器。先排除本轮用户刚刚提交的正文，避免把用户消息当成助手回复。
      var turns = E.all('main [data-testid^="conversation-turn"], [role="main"] [data-testid^="conversation-turn"], main article, [role="main"] article, article[data-testid^="conversation-turn"], div[data-testid^="conversation-turn"]');
      var fallback = [];
      for (var j = 0; j < turns.length; j++) {
        var turn = turns[j];
        if (!E.messageVisible(turn) || E.isSentUserText(turn)) continue;
        if (turn.querySelector('[data-message-author-role="user"]')) continue;
        var content = E.first('.markdown, .prose, [class*="markdown"], [data-testid*="message-content"], [data-message-content]', turn);
        if (content || /copy|regenerate|retry|good-response|bad-response/i.test(String(turn.innerHTML || '').slice(-4000))) fallback.push(turn);
      }
      if (fallback.length) {
        E._lastAssistantSource = 'conversation-turn-fallback';
        return fallback;
      }

      // 兼容没有 role/testid 的新版布局：只在主聊天区域内找消息正文，且排除刚发送的用户内容。
      var scope = E.first('main, [role="main"]');
      if (scope) {
        var configured = E.all(E.cfg.reply, scope);
        for (var k = 0; k < configured.length; k++) {
          var candidate = configured[k];
          if (!E.messageVisible(candidate) || E.isSentUserText(candidate)) continue;
          if (candidate.closest('form') || candidate.closest('[contenteditable="true"]')) continue;
          fallback.push(candidate);
        }
        if (fallback.length) {
          // 去掉彼此包含的父子节点，保留最深的正文节点。
          var unique = [];
          for (var q = 0; q < fallback.length; q++) {
            var contained = false;
            for (var z = 0; z < fallback.length; z++) if (q !== z && fallback[z].contains(fallback[q])) { contained = true; break; }
            if (!contained) unique.push(fallback[q]);
          }
          if (unique.length) { E._lastAssistantSource = 'configured-main-reply-selector'; return unique; }
        }
      }
      E._lastAssistantSource = 'none';
      return [];
    };

    E.assistantContent = function (message) {
      if (!message) return null;
      var selectors = ['[data-testid*="message-content"]', '[data-message-content]', '.markdown', '.prose', '[class*="markdown"]', '.agent-turn'];
      for (var i = 0; i < selectors.length; i++) {
        var nodes = E.all(selectors[i], message);
        for (var j = 0; j < nodes.length; j++) {
          if (E.vis(nodes[j]) && !nodes[j].closest('.reasoning-markdown, [data-testid*="reasoning"]')) return nodes[j];
        }
      }
      return message;
    };

    E.serialize = function (el) {
      if (!el) return '';
      var clone = el.cloneNode(true);
      var remove = clone.querySelectorAll('button, [role="button"], [data-testid*="copy"], [data-testid*="feedback"], svg, script, style');
      for (var r = remove.length - 1; r >= 0; r--) remove[r].parentNode.removeChild(remove[r]);
      var pres = clone.querySelectorAll('pre');
      for (var i = 0; i < pres.length; i++) {
        var pre = pres[i];
        var code = pre.querySelector('code');
        var lang = '';
        if (code) {
          var cls = String(code.className || '') + ' ' + String(pre.className || '');
          var m = /language-([a-z0-9+#_-]+)/i.exec(cls);
          if (m) lang = m[1];
        }
        var content = code ? (code.innerText || code.textContent || '') : (pre.innerText || pre.textContent || '');
        pre.parentNode.replaceChild(document.createTextNode('\n```' + lang + '\n' + content.replace(/\s+$/, '') + '\n```\n'), pre);
      }
      return String(clone.innerText || clone.textContent || '').replace(/\u00a0/g, ' ').trim();
    };

    E.serializeCached = function (el) {
      if (!el) return '';
      var raw = el.innerText || el.textContent || '';
      if (E._cacheNode === el && E._cacheRaw === raw) return E._cacheText;
      E._cacheNode = el;
      E._cacheRaw = raw;
      E._cacheText = E.serialize(el);
      return E._cacheText;
    };

    E.replyState = function (beforeAssistantCount) {
      var messages = E.assistantMessages();
      var count = messages.length;
      var last = count ? messages[count - 1] : null;
      // 节点身份比总数更能适应 ChatGPT 的虚拟列表/历史消息裁剪。
      var lastRaw = last ? String(last.innerText || last.textContent || '') : '';
      var fresh = !!last && (last !== E._baselineAssistant || count > E._baselineAssistantCount ||
        lastRaw !== E._baselineAssistantText ||
        (typeof beforeAssistantCount === 'number' && count > beforeAssistantCount));
      var body = fresh && last ? E.assistantContent(last) : null;
      var text = body ? E.serializeCached(body) : '';
      var actions = last ? E.all('button, [role="button"]', last).length : 0;
      var limit = E.conversationLimit();
      return {
        has: !!(body && text.length > 0),
        text: text,
        actions: actions,
        messages: E.messageNodes().length,
        assistantCount: count,
        assistantSource: E._lastAssistantSource,
        rawTextLength: lastRaw.length,
        replyTag: last ? String(last.tagName || '') : '',
        fresh: fresh,
        generating: E.generating(),
        rateLimit: E.rateLimit(),
        conversationLimit: limit.detected,
        conversationLimitReason: limit.reason
      };
    };

    E.generating = function () {
      if (E.cfg.generating && E.first(E.cfg.generating)) return true;
      var selectors = [
        'button[data-testid*="stop"]',
        'button[aria-label*="Stop generating"]',
        'button[aria-label*="Stop response"]',
        'button[aria-label*="停止生成"]',
        'button[aria-label*="停止响应"]',
        'button[title*="Stop generating"]',
        'button[title*="停止生成"]'
      ];
      for (var i = 0; i < selectors.length; i++) if (E.first(selectors[i])) return true;
      var assistants = E.assistantMessages();
      var latest = assistants.length ? assistants[assistants.length - 1] : null;
      if (latest && ((latest.matches && (latest.matches('[data-is-streaming="true"], [aria-busy="true"]'))) || E.first('[data-is-streaming="true"], [aria-busy="true"]', latest))) return true;
      var buttons = E.all('button, [role="button"]');
      for (var j = 0; j < buttons.length; j++) {
        if (!E.vis(buttons[j])) continue;
        var label = ((buttons[j].getAttribute('aria-label') || '') + ' ' + (buttons[j].getAttribute('title') || '') + ' ' + (buttons[j].getAttribute('data-testid') || '')).toLowerCase();
        if (/stop generating|stop response|停止生成|停止响应|停止回答/.test(label)) return true;
      }
      return false;
    };

    E.rateLimit = function () {
      var t = (document.body ? document.body.innerText : '') || '';
      var tail = t.slice(-6000);
      return tail.indexOf('消息发送过于频繁') >= 0 || tail.indexOf('请求过于频繁') >= 0 || tail.indexOf('发送太频繁') >= 0 || tail.indexOf('Too many requests') >= 0;
    };

    E.userSent = function (text, beforeUsers) {
      var needle = E.norm(text);
      if (!needle) return false;
      var users = E.userMessages();
      var start = (typeof beforeUsers === 'number' && beforeUsers >= 0) ? Math.min(beforeUsers, users.length) : Math.max(0, users.length - 4);
      for (var i = users.length - 1; i >= start; i--) {
        var body = E.norm(users[i].innerText || users[i].textContent || '');
        if (body === needle || body.indexOf(needle) >= 0 || (needle.length > 150 && body.length > 50 && needle.indexOf(body) >= 0)) return true;
      }
      return false;
    };

    E.submitState = function (text, beforeUsers, beforeMessages) {
      var state = E.inputState();
      var users = E.userMessages();
      var limit = E.conversationLimit();
      return {
        messages: E.messageNodes().length,
        userMessages: users.length,
        submitted: E.userSent(text, beforeUsers),
        generating: E.generating(),
        rateLimit: E.rateLimit(),
        conversationLimit: limit.detected,
        conversationLimitReason: limit.reason,
        inputFound: state.found,
        inputEmpty: state.empty,
        inputMatches: E.inputMatches(text),
        inputContains: E.inputContains(text),
        inputLength: state.length,
        messageCountIncreased: typeof beforeMessages === 'number' && E.messageNodes().length > beforeMessages
      };
    };

    E.beforeSend = function (text) {
      E._lastSentText = String(text || '');
      var state = E.inputState();
      var assistants = E.assistantMessages();
      var users = E.userMessages();
      E._baselineAssistant = assistants.length ? assistants[assistants.length - 1] : null;
      E._baselineAssistantCount = assistants.length;
      E._baselineAssistantText = E._baselineAssistant ? String(E._baselineAssistant.innerText || E._baselineAssistant.textContent || '') : '';
      var main = E.first('main, [role="main"]');
      E._baselineMainText = main ? E.norm(main.innerText || main.textContent || '').slice(-1800) : '';
      return {
        count: assistants.length,
        assistantCount: assistants.length,
        messages: E.messageNodes().length,
        userMessages: users.length,
        inputLength: state.length,
        inputFound: state.found,
        sample: assistants.length ? String(assistants[assistants.length - 1].innerText || '').slice(-160) : ''
      };
    };

    // 只识别“当前单个对话长度已满”的明确提示；账号额度、请求频率限制不属于此类。
    E.conversationLimit = function () {
      var patterns = [
        /this conversation is getting too long/i,
        /this conversation is too long to continue/i,
        /this (?:chat|conversation) has reached (?:its|the) maximum length/i,
        /you(?:'|’)ve reached the maximum length for this conversation/i,
        /(?:maximum length|maximum size) for this conversation/i,
        /this conversation has reached (?:its|the) (?:maximum )?(?:length|limit)/i,
        /conversation is full[\s\S]{0,100}start a new chat/i,
        /start a new chat to continue/i,
        /start a new conversation to continue/i,
        /当前(?:会话|对话|聊天).{0,16}(?:达到|已达|超过).{0,16}(?:长度上限|最大长度|消息上限|长度限制)/,
        /(?:此|该)(?:会话|对话|聊天).{0,16}(?:已达到|达到).{0,16}(?:最大长度|长度上限|消息上限)/,
        /(?:您|你)?(?:已达到|达到了).{0,12}(?:此|当前|本次)(?:会话|对话|聊天).{0,16}(?:最大长度|长度上限|消息上限)/,
        /(?:请|需要)(?:开始|新建|开启)新(?:聊天|对话).{0,12}(?:继续|接着)/,
        /对话太长.{0,24}(?:新建|开始)新(?:聊天|对话)/
      ];
      var candidates = [];
      var assistants = E.assistantMessages();
      if (assistants.length) {
        var latest = assistants[assistants.length - 1];
        var latestRaw = String(latest.innerText || latest.textContent || '');
        var isNewAssistant = !E._baselineAssistant || latest !== E._baselineAssistant || latestRaw !== E._baselineAssistantText;
        if (isNewAssistant) candidates.push(latestRaw);
      }
      var notices = E.all('[role="alert"], [role="dialog"], [data-testid*="toast"], [data-testid*="notice"], [data-state="open"]');
      for (var i = 0; i < notices.length && i < 12; i++) {
        if (E.vis(notices[i])) candidates.push(String(notices[i].innerText || notices[i].textContent || ''));
      }
      // 某些版本把限制提示放在主区域末尾而非 assistant 节点中；只检查很短的页面尾部。
      var main = E.first('main, [role="main"]');
      if (main) {
        var mainText = E.norm(main.innerText || main.textContent || '');
        var baseline = E._baselineMainText || '';
        var delta = '';
        if (baseline) {
          var baselineAt = mainText.lastIndexOf(baseline);
          // 仅当发送前快照仍能在当前主区域中定位时，才把其后的内容视为增量。
          // 若页面虚拟列表重排/裁剪导致快照消失，不回退扫描旧历史尾部，避免误触发新会话。
          if (baselineAt >= 0) delta = mainText.substring(baselineAt + baseline.length);
        }
        // 用户刚发送的正文也会进入 main；若用户正在讨论这些错误文案，不能把自己的输入当成平台限制提示。
        var sentText = E.norm(E._lastSentText || '');
        if (delta && sentText) {
          var sentAt = delta.lastIndexOf(sentText);
          if (sentAt >= 0) delta = delta.substring(sentAt + sentText.length);
        }
        if (delta) candidates.push(delta.slice(-1800));
      }
      for (var c = 0; c < candidates.length; c++) {
        var text = E.norm(candidates[c]).slice(-2400);
        if (!text) continue;
        for (var p = 0; p < patterns.length; p++) {
          if (patterns[p].test(text)) return { detected: true, reason: text.slice(-420) };
        }
      }
      return { detected: false, reason: '' };
    };

    E.newChatPoint = function () {
      var selectors = [
        'button[data-testid="create-new-chat-button"]',
        '[role="button"][data-testid="create-new-chat-button"]',
        'a[data-testid="create-new-chat-button"]',
        'button[aria-label*="New chat" i]',
        'button[aria-label*="New conversation" i]',
        'button[aria-label*="新建聊天"]',
        'button[aria-label*="新建对话"]',
        'button[aria-label*="新聊天"]',
        'a[aria-label*="New chat" i]',
        'a[aria-label*="新建聊天"]'
      ];
      for (var i = 0; i < selectors.length; i++) {
        var el = E.first(selectors[i]);
        if (!el) continue;
        var disabled = !!el.disabled || el.getAttribute('aria-disabled') === 'true';
        var rect = el.getBoundingClientRect();
        if (!disabled && rect.width >= 4 && rect.height >= 4) {
          return {
            found: true,
            x: rect.left + rect.width / 2,
            y: rect.top + rect.height / 2,
            label: (el.getAttribute('aria-label') || el.getAttribute('title') || el.innerText || 'New chat').replace(/\s+/g, ' ').trim().slice(0, 80),
            selector: selectors[i],
            testid: el.getAttribute('data-testid') || ''
          };
        }
      }
      // 兼容 data-testid 变化：按可见可点击元素的明确标签匹配，避免误点普通导航项。
      var nodes = E.all('button, [role="button"], a');
      for (var n = 0; n < nodes.length; n++) {
        var node = nodes[n];
        if (!E.vis(node) || node.disabled || node.getAttribute('aria-disabled') === 'true') continue;
        var label = E.norm((node.getAttribute('aria-label') || '') + ' ' + (node.getAttribute('title') || '') + ' ' + (node.innerText || ''));
        if (!/^(new chat|new conversation|新建聊天|新建对话|新聊天|开始新聊天)$/i.test(label)) continue;
        var box = node.getBoundingClientRect();
        return { found: true, x: box.left + box.width / 2, y: box.top + box.height / 2, label: label.slice(0, 80), selector: 'text-label', testid: node.getAttribute('data-testid') || '' };
      }
      return { found: false, reason: '未找到可见且启用的 ChatGPT 新建聊天按钮。' };
    };

    E.conversationState = function () {
      var input = E.inputState();
      var assistants = E.assistantMessages();
      var users = E.userMessages();
      return {
        url: location.href,
        inputFound: input.found,
        inputLength: input.length,
        messages: E.messageNodes().length,
        userMessages: users.length,
        assistantMessages: assistants.length,
        generating: E.generating()
      };
    };

    E.buttons = function () {
      var nodes = E.all('button, [role="button"]');
      var out = [];
      for (var i = 0; i < nodes.length && out.length < 18; i++) {
        var el = nodes[i];
        if (!E.vis(el)) continue;
        var label = (el.getAttribute('aria-label') || el.getAttribute('title') || '').replace(/\s+/g, ' ').slice(0, 32);
        var testid = (el.getAttribute('data-testid') || '').slice(0, 32);
        var text = (el.innerText || '').replace(/\s+/g, ' ').trim().slice(0, 20);
        out.push(el.tagName + '|testid=' + testid + '|label=' + label + '|text=' + text + '|disabled=' + (!!el.disabled || el.getAttribute('aria-disabled') === 'true'));
      }
      return out;
    };

    E.classes = function () {
      var seen = {}, out = [], nodes = E.all('[class]');
      for (var i = 0; i < nodes.length && out.length < 20; i++) {
        var c = String(nodes[i].className || '');
        if (/markdown|message|chat|answer|reply|prompt|composer|prose/i.test(c) && !seen[c]) {
          seen[c] = true;
          out.push(c.slice(0, 80));
        }
      }
      return out;
    };

    E.diag = function () {
      var input = E.inputState();
      var send = E.sendPoint();
      var assistants = E.assistantMessages();
      var users = E.userMessages();
      return {
        url: location.href,
        title: document.title,
        input: input.found,
        inputTag: input.tag,
        inputLength: input.length,
        inputActive: input.active,
        placeholder: (E.input() && E.input().getAttribute('placeholder')) || '',
        send: !!send.found,
        sendLabel: send.label || '',
        replies: assistants.length,
        assistantMessages: assistants.length,
        assistantSource: E._lastAssistantSource,
        assistantSamples: assistants.slice(-3).map(function (m) { return String(m.innerText || m.textContent || '').replace(/\s+/g, ' ').slice(0, 120); }),
        userMessages: users.length,
        messages: E.messageNodes().length,
        generating: E.generating(),
        conversationLimit: E.conversationLimit(),
        newChat: E.newChatPoint(),
        login: !!document.querySelector('input[type="password"]'),
        buttons: E.buttons(),
        classes: E.classes(),
        mainFound: !!E.first('main, [role=\"main\"]'),
        roleAssistantRaw: E.all('[data-message-author-role=\"assistant\"]').length,
        roleUserRaw: E.all('[data-message-author-role=\"user\"]').length,
        turnCandidates: E.all('main [data-testid^=\"conversation-turn\"], main article, [role=\"main\"] [data-testid^=\"conversation-turn\"]').length,
        markdownCandidates: E.all('main .markdown, main .prose, main [data-testid*=\"message-content\"]').length,
        mainTextTail: (E.first('main, [role=\"main\"]') ? String(E.first('main, [role=\"main\"]').innerText || '').replace(/\s+/g, ' ').slice(-700) : ''),
        sample: (document.body ? document.body.innerText : '').replace(/\s+/g, ' ').slice(0, 220)
      };
    };

    window.__sagent = E;
    return 'ok';
  } catch (err) {
    return 'err:' + String(err && err.stack ? err.stack : err);
  }
})()

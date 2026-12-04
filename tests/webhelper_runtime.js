'use strict';

// Dependency-free smoke/regression test for the ChatGPT DOM helper.
// Run with: node tests/webhelper_runtime.js
const fs = require('fs');
const vm = require('vm');
const path = require('path');

function element(options) {
  options = options || {};
  const attrs = options.attrs || {};
  return Object.assign({
    isConnected: true,
    nodeType: 1,
    tagName: 'DIV',
    innerText: '',
    textContent: '',
    disabled: false,
    getAttribute: function (name) { return Object.prototype.hasOwnProperty.call(attrs, name) ? attrs[name] : null; },
    getBoundingClientRect: function () { return { left: 10, top: 20, width: 80, height: 24, right: 90, bottom: 44 }; },
    matches: function () { return false; },
    closest: function () { return null; },
    contains: function () { return false; },
    scrollIntoView: function () {},
    querySelectorAll: function () { return []; },
    querySelector: function () { return null; }
  }, options);
}

function assert(condition, message) {
  if (!condition) throw new Error(message);
}

const sourcePath = path.join(__dirname, '..', 'assets', 'sagent_helper.js');
const source = fs.readFileSync(sourcePath, 'utf8');
let assistantMessages = [];
let userMessages = [];
let alertNode = null;
const main = element({ innerText: '历史对话内容' });
const newChatButton = element({
  tagName: 'BUTTON',
  innerText: 'New chat',
  attrs: { 'data-testid': 'create-new-chat-button', 'aria-label': 'New chat' }
});

const document = {
  title: 'ChatGPT',
  activeElement: null,
  body: { innerText: '' },
  querySelectorAll: function (selector) {
    if (selector.indexOf('[data-message-author-role="assistant"]') >= 0) return assistantMessages;
    if (selector.indexOf('[data-message-author-role="user"]') >= 0) return userMessages;
    if (selector.indexOf('[role="alert"]') >= 0) return alertNode ? [alertNode] : [];
    if (selector === 'main, [role="main"]' || selector === 'main' || selector === '[role="main"]') return [main];
    if (selector.indexOf('conversation-turn') >= 0 || selector.indexOf('article') >= 0 || selector.indexOf('data-chatgpt-assistant-response') >= 0) return [];
    if (selector.indexOf('create-new-chat-button') >= 0) return [newChatButton];
    if (selector === 'button, [role="button"], a') return [newChatButton];
    return [];
  },
  createTextNode: function (value) { return { nodeType: 3, nodeValue: value }; }
};
const window = {
  innerHeight: 900,
  innerWidth: 1600,
  getComputedStyle: function () { return { visibility: 'visible', display: 'block', opacity: '1' }; },
  getSelection: function () { return { removeAllRanges: function () {}, addRange: function () {} }; }
};
window.window = window;
window.document = document;
const context = {
  window: window,
  document: document,
  location: { href: 'https://chatgpt.com/' },
  __CFG__: { input: '', generating: '' },
  console: console,
  setTimeout: setTimeout,
  clearTimeout: clearTimeout
};

const result = vm.runInNewContext(source, context, { filename: 'sagent_helper.js' });
assert(result === 'ok', 'helper injection failed: ' + result);
const helper = window.__sagent;
assert(helper && helper.v === 18, 'expected helper v18');

alertNode = element({ innerText: 'This conversation is getting too long. Start a new chat to continue.' });
assert(helper.conversationLimit().detected, 'English conversation limit was not detected');

alertNode = element({ innerText: '当前对话已达到长度上限，请新建聊天继续。' });
assert(helper.conversationLimit().detected, 'Chinese conversation limit was not detected');

alertNode = element({ innerText: 'You have reached your account usage limit.' });
assert(!helper.conversationLimit().detected, 'account quota must not trigger new-chat rollover');

alertNode = element({ innerText: 'Too many requests. Please try again later.' });
assert(!helper.conversationLimit().detected, 'rate limit must not trigger new-chat rollover');

alertNode = null;
main.innerText = '旧记录：This conversation is getting too long. Start a new chat to continue.';
helper.beforeSend('continue the task');
main.innerText += ' New user message submitted.';
assert(!helper.conversationLimit().detected, 'stale history must not trigger rollover');
main.innerText = '虚拟列表重新渲染：旧消息仍包含 This conversation is getting too long. Start a new chat to continue.；但无法定位发送前快照。';
assert(!helper.conversationLimit().detected, 'reordered stale history must not trigger rollover');
main.innerText = '历史对话内容';
const quotedLimitText = 'This conversation is getting too long. Start a new chat to continue.';
helper.beforeSend(quotedLimitText);
main.innerText += ' ' + quotedLimitText;
assert(!helper.conversationLimit().detected, 'user text quoting the limit phrase must not trigger rollover');
main.innerText = '历史对话内容';
helper.beforeSend('another task');
main.innerText += ' New user message submitted. This conversation is getting too long. Start a new chat to continue.';
assert(helper.conversationLimit().detected, 'new conversation-limit text in page delta was not detected');

const point = helper.newChatPoint();
assert(point.found, 'new-chat button was not found');
assert(point.x === 50 && point.y === 32, 'new-chat click point is incorrect');
assert(point.testid === 'create-new-chat-button', 'new-chat button identity is incorrect');

newChatButton.disabled = true;
assert(!helper.newChatPoint().found, 'disabled new-chat button must not be returned');

console.log('PASS: helper v18, EN/ZH conversation-limit detection, stale-history suppression, account/rate separation, button targeting and disabled-state handling');

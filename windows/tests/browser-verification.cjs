// Synthetic WebView environment. No requests, login, accounts or provider calls.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../src/Tarvis.Core/BrowserVerification.cs'), 'utf8');
const match = source.match(/public static string Script\(string nonce\) => """\n([\s\S]*?)\n {8}"""\.Replace/);
assert.ok(match, 'Cannot find reviewed observer');
const script = match[1].replace('__NONCE__', JSON.stringify('synthetic-nonce'));
const endpoint = 'https://api.vk.ru/method/captchaNotRobot.check?opaque=not-recorded';
let cases = 0;
function environment(host = 'id.vk.ru') {
  const messages = [], requests = [];
  class Xhr extends EventTarget {
    open(method, url) { this.url = url; return 'opened'; }
    send(body) { this.body = body; return 'sent'; }
    complete(json, status = 200) { this.status = status; this.responseType = 'json'; this.response = json; this.dispatchEvent(new Event('load')); }
  }
  const env = { URL, XMLHttpRequest: Xhr, location: {protocol:'https:', port:'', hostname:host, href:`https://${host}/opaque`},
    chrome:{webview:{postMessage(value) { messages.push(JSON.parse(JSON.stringify(value))); }}},
    fetch(...args) { requests.push(args); return env.result; } };
  env.window = env;
  vm.runInNewContext(script, env);
  return {env, messages, requests};
}
const tick = () => new Promise(resolve => setImmediate(resolve));
function response(value, status = 200) { return {ok:status < 400, status, clone:() => ({json:async () => value})}; }
async function fetchCase(json, expected, status = 200) {
  const {env, messages, requests} = environment();
  env.result = Promise.resolve(response(json, status));
  const options = {method:'POST', body:'synthetic-private-input'};
  assert.equal(env.fetch(endpoint, options), env.result, 'Original promise must be returned');
  await tick();
  assert.deepEqual(requests, [[endpoint, options]], 'Request must remain byte-identical and occur only once');
  assert.deepEqual(messages, [{kind:'wdtt-verification', nonce:'synthetic-nonce', ...expected}]);
  const serialized = JSON.stringify(messages);
  for (const secret of ['private-proof', 'private-message', 'private-input', 'not-recorded']) assert.ok(!serialized.includes(secret));
  cases++;
}
(async () => {
  await fetchCase({response:{success_token:'private-proof'}}, {status:'accepted', code:null});
  await fetchCase({error:{error_code:14, error_msg:'private-message'}}, {status:'rejected', code:14});
  await fetchCase({error:{error_code:'private-message'}}, {status:'rejected', code:null});
  await fetchCase({error:{error_code:-1}}, {status:'rejected', code:null});
  await fetchCase({}, {status:'http', code:429}, 429);
  {
    const {env, messages} = environment(); env.result = Promise.reject(new Error('private-message'));
    await assert.rejects(env.fetch(endpoint)); await tick();
    assert.deepEqual(messages, [{kind:'wdtt-verification', nonce:'synthetic-nonce', status:'network', code:null}]); cases++;
  }
  for (const url of ['https://api.vk.ru/method/users.get', 'https://api.vk.ru.foreign.example/method/captchaNotRobot.check',
    'http://api.vk.ru/method/captchaNotRobot.check', 'https://api.vk.ru:444/method/captchaNotRobot.check',
    'https://user@api.vk.ru/method/captchaNotRobot.check']) {
    const {env, messages} = environment(); env.result = Promise.resolve(response({response:{success_token:'private-proof'}}));
    await env.fetch(url); await tick(); assert.deepEqual(messages, []); cases++;
  }
  {
    const {env, messages} = environment('foreign.example'); env.result = Promise.resolve(response({error:{error_code:14}}));
    await env.fetch(endpoint); await tick(); assert.deepEqual(messages, []); cases++;
  }
  for (const url of [new URL(endpoint), {url:endpoint}]) {
    const {env, messages} = environment(); env.result = Promise.resolve(response({error:{error_code:14}}));
    await env.fetch(url); await tick(); assert.equal(messages[0].code, 14); cases++;
  }
  for (const event of ['load', 'error', 'timeout']) {
    const {env, messages} = environment(); const xhr = new env.XMLHttpRequest();
    assert.equal(xhr.open('POST', endpoint), 'opened'); assert.equal(xhr.send('private-input'), 'sent');
    if (event === 'load') xhr.complete({error:{error_code:14}}); else xhr.dispatchEvent(new Event(event));
    assert.equal(messages.length, 1); assert.equal(messages[0].status, event === 'load' ? 'rejected' : 'network'); cases++;
  }
  {
    const {env, messages} = environment(); const xhr = new env.XMLHttpRequest();
    xhr.open('POST', endpoint); xhr.send('private-input');
    xhr.open('GET', 'https://api.vk.ru/method/users.get'); xhr.send(); xhr.complete({error:{error_code:14}});
    assert.deepEqual(messages, [], 'Old observer must not inspect a reused foreign request'); cases++;
  }
  const sessionSource = fs.readFileSync(path.join(__dirname, '../src/Tarvis.Core/BrowserSession.cs'), 'utf8');
  const bridgeMatch = sessionSource.match(/public static string BridgeScript[^\n]*=> """\n([\s\S]*?)\n {8}"""\.Replace/);
  assert.ok(bridgeMatch);
  const settings = {source:'https://wdttplus.ru/opaque/page', context:'synthetic-context', nonce:'synthetic-nonce'};
  const bridge = bridgeMatch[1].replace('__WDTT_SETTINGS__', JSON.stringify(settings));
  function hostPage(origin, pathname) {
    const messages = [], listeners = {}, host = {};
    const env = {location:{protocol:'https:', origin, pathname}, crypto:require('node:crypto').webcrypto,
      setTimeout:()=>1, clearTimeout(){}, addEventListener(name, callback){listeners[name]=callback;},
      chrome:{webview:{addEventListener(name, callback){host[name]=callback;},postMessage(message){messages.push(message);}}}};
    env.window=env;vm.runInNewContext(bridge,env);return {env,messages,listeners,host};
  }
  {
    const {env,messages,listeners,host} = hostPage('https://wdttplus.ru','/opaque/page');
    assert.ok(env.WDTTWindow, 'Actual iframe document must receive its native channel');
    let completed=false;const request=env.WDTTWindow.request('account',{name:'Synthetic'}).then(value=>{completed=true;return value;});
    const sent=messages[0];assert.equal(sent.context,settings.context);assert.equal(sent.nonce,settings.nonce);
    host.message({data:{...settings,nonce:'old',reply:sent.id,value:'continue'}});await tick();assert.equal(completed,false);
    host.message({data:{...settings,reply:sent.id,value:'continue'}});assert.equal(await request,'continue');cases++;
    host.message({data:{...settings,kind:'captcha',pending:true}});
    assert.equal(env.__wdttCaptchaPending,true);assert.equal(typeof env.__wdttCaptchaHeartbeat,'number');
    host.message({data:{...settings,nonce:'old',kind:'captcha',pending:false}});assert.equal(env.__wdttCaptchaPending,true);
    host.message({data:{...settings,kind:'captcha',pending:false}});assert.equal(env.__wdttCaptchaPending,false);cases++;
    listeners.error({target:{tagName:'SCRIPT',src:'https://wdttplus.ru/private?key=secret-capability'}});
    assert.equal(messages.length,2);assert.equal(messages[1].method,'failed');
    assert.equal(messages[1].value.reason,'script');assert.ok(!JSON.stringify(messages).includes('secret-capability'));cases++;
  }
  for (const [origin,pathname] of [['https://vk.ru','/opaque/page'],['https://wdttplus.ru','/opaque/page/'],['https://wdttplus.ru','/other']]) {
    assert.equal(hostPage(origin,pathname).env.WDTTWindow,undefined,'Other documents cannot receive the native channel');cases++;
  }
  const captchaSource = fs.readFileSync(path.join(__dirname, '../src/Tarvis.Core/BrowserCaptcha.cs'), 'utf8');
  const captchaMatch = captchaSource.match(/public static string Script[^\n]*=> """\n([\s\S]*?)\n {8}"""\.Replace/);
  assert.ok(captchaMatch);
  const captchaScript = captchaMatch[1].replace('__NONCE__',JSON.stringify('synthetic-nonce'));
  function captchaPage(host='id.vk.ru') {
    let mode='clear',now=1000,scan=()=>{};const messages=[],events={},inputs={};
    const node=()=>({isConnected:true,parentElement:null,getClientRects:()=>[{}],getBoundingClientRect:()=>({width:100,height:50}),querySelectorAll:()=>[]});
    const root=node(),puzzle=node(),label=node(),error=node(),input={...node(),type:'checkbox',labels:[label]};
    input.getClientRects=()=>[];
    root.querySelectorAll=()=>mode==='error'?[error]:[];
    const env={crypto:require('node:crypto').webcrypto,Uint8Array,Date:{now:()=>now},
      location:{protocol:'https:',port:'',hostname:host,pathname:'/opaque'},
      setInterval(fn){scan=fn;return 1},clearInterval(){},addEventListener(n,f){events[n]=f},
      getComputedStyle:()=>({display:'block',visibility:'visible',opacity:mode==='hidden'?'0':'1',contentVisibility:'visible'}),
      document:{getElementById:()=>mode==='checkbox'?input:null,addEventListener(n,f){inputs[n]=f},
        querySelectorAll(selector){if(mode==='clear')return [];if(selector.includes('SliderCaptcha'))return mode==='complex'||mode==='hidden'?[puzzle]:[];if(selector.includes('iframe'))return [];return [root];}},
      chrome:{webview:{postMessage(message){messages.push(JSON.parse(JSON.stringify(message)))}}}};
    env.window=env;vm.runInNewContext(captchaScript,env);
    return {messages,events,inputs,change(value,advance=0){mode=value;now+=advance;scan();},advance(value){now+=value;scan();}};
  }
  {
    const page=captchaPage();page.change('checkbox');assert.equal(page.messages.at(-1).state,'checkbox');
    page.advance(8100);assert.equal(page.messages.at(-1).state,'manual');cases++;
    page.change('clear');page.advance(1600);assert.equal(page.messages.at(-1).state,'clear');cases++;
    page.change('complex');assert.equal(page.messages.at(-1).state,'manual');cases++;
    page.change('error');assert.equal(page.messages.at(-1).state,'error');cases++;
    page.events.pagehide();assert.equal(page.messages.at(-1).state,'clear');cases++;
    for(const message of page.messages){assert.equal(message.nonce,'synthetic-nonce');assert.match(message.frame,/^[a-f0-9]{32}$/);assert.deepEqual(Object.keys(message).sort(),['frame','kind','nonce','state']);}
  }
  {
    const page=captchaPage();page.change('hidden');assert.equal(page.messages.at(-1).state,'clear');cases++;
    page.change('checkbox');page.inputs.pointerdown({isTrusted:true});assert.equal(page.messages.at(-1).state,'manual');cases++;
  }
  {
    const page=captchaPage('foreign.example');page.change('complex');assert.deepEqual(page.messages,[]);cases++;
  }
  console.log(`Browser verification observer: ${cases} synthetic cases passed; no network requests.`);
})().catch(error => { console.error(error); process.exitCode = 1; });

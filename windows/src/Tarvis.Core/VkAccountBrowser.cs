using System.Text.Json;

namespace Tarvis.Core;

public static class VkAccountBrowser
{
    public static bool ReturnPage(string value) => VkAccountPolicy.TrustedPage(value) && new Uri(value) is { Host: "calls.vk.ru" } u &&
        u.AbsolutePath is "/" or "/index.php";
    // Runs only on the canonical official Calls document after an explicit
    // login/refresh action. No form, password or cookie-store access.
    public static string SessionScript(string nonce, bool forceRefresh = false) => """
        (async()=>{const nonce=NONCE;
        if(window.top!==window)return;
        const officialReturn=()=>location.origin==='https://calls.vk.ru'&&/^\/(index\.php)?$/.test(location.pathname);
        const canonical=()=>officialReturn()&&!location.search&&!location.hash;
        if(!officialReturn())return;
        if(window.__tarvisVkAttempt===nonce)return;window.__tarvisVkAttempt=nonce;
        const active=()=>window.__tarvisVkAttempt===nonce&&officialReturn();
        const send=x=>{if(active())chrome.webview.postMessage({nonce,...x});};try{
          send({stage:'capture_started'});
          for(let i=0;i<120&&active()&&(typeof window.vkApi?.login!=='function'||!(Number(window.vk?.id)>0));i++)await new Promise(r=>setTimeout(r,250));
          if(!active())return;
          if(typeof window.vkApi?.login!=='function'){send({error:'WEB_PROTOCOL'});return;}
          if(!(Number(window.vk?.id)>0)){send({error:'LOGIN_REQUIRED'});return;}
          if(!canonical()){send({stage:'return_ready'});return;}
          send({stage:'site_ready'});
          let timer;const timeout=new Promise(resolve=>{timer=setTimeout(()=>resolve({error:'WEB_SESSION_TIMEOUT'}),15000);});
          let r;try{r=await Promise.race([window.vkApi.login('web_token',{}, {},FORCE),timeout]);}finally{clearTimeout(timer);}
          if(!active()||!canonical())return;
          if(r?.error==='WEB_SESSION_TIMEOUT'){send({error:r.error});return;}
          if(typeof r?.access_token!=='string'){send({error:'SESSION_EXPIRED'});return;}
          send({token:r.access_token,uid:String(window.vk.id),expires:Number(r.expires)||0});
        }catch(e){send({error:'SESSION_EXPIRED'});}})();
        """.Replace("NONCE", JsonSerializer.Serialize(nonce)).Replace("FORCE", forceRefresh ? "true" : "false");
}

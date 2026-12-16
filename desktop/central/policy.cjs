const loopback=['127.0.0.1','localhost','[::1]']
function valid(url) {
  if(typeof url!=='string'||url.length>4096)return false
  try{
    const u=new URL(url)
    return !u.username&&!u.password&&(u.protocol==='https:'||(u.protocol==='http:'&&loopback.includes(u.hostname)))
  }catch{return false}
}
function clean(apps){
  if(!Array.isArray(apps)||apps.length>64) return null
  const ids=new Set(),out=[]
  for(const a of apps){
    if(!a||typeof a.id!=='string'||!/^[-a-z0-9_]{1,64}$/.test(a.id)||ids.has(a.id)||!valid(a.url)||
       typeof a.name!=='string'||!a.name.trim()||a.name.length>48||!['ia','other'].includes(a.group))return null
    const u=new URL(a.url)
    if([...u.searchParams.keys()].some(k=>/token|secret|password|pairing|access.key|code|auth|signature|session|key/i.test(k)) || u.hash)return null
    ids.add(a.id);out.push({id:a.id,name:a.name.trim(),url:a.url,group:a.group})
  }
  return out
}
function feed(raw){
  if(!raw||raw.version!==1||!Number.isSafeInteger(raw.at)||Math.abs(Date.now()-raw.at)>45000||
     !Array.isArray(raw.agents)||raw.agents.length>64)return null
  return {version:1,at:raw.at,agents:raw.agents.filter(a=>a&&typeof a.id==='string'&&/^[a-f0-9]{16}$/.test(a.id)&&
    ['working','waiting','idle'].includes(a.state)&&['claude','codex','antigravity','other'].includes(a.provider)&&
    Number.isSafeInteger(a.started)).map(({id,state,provider,started})=>({id,state,provider,started}))}
}
module.exports={valid,clean,feed}

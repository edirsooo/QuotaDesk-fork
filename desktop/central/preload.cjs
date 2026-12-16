const {contextBridge,ipcRenderer}=require('electron')
contextBridge.exposeInMainWorld('qd',{
  send:(action,data)=>ipcRenderer.send('command',action,data),
  onState:fn=>{ipcRenderer.on('state',(_,state)=>fn(state));ipcRenderer.send('command','ready')}
})

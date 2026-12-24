import {useState,type FormEvent} from 'react'
import {Activity,ArrowRight,ShieldAlert} from 'lucide-react'
import {api,ApiError} from './api'
import {Feedback} from './ui'

export function Login({first}:{first:boolean}){
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  async function submit(event:FormEvent<HTMLFormElement>){
    event.preventDefault()
    if(busy)return
    const fields=new FormData(event.currentTarget)
    const name=String(fields.get('name')).trim(),password=String(fields.get('password'))
    if(first&&password!==fields.get('again'))return setError('Passwords do not match.')
    setBusy(true)
    setError('')
    try{
      await api(first?'setup':'login',{name,password,role:'Admin'},AbortSignal.timeout(30000))
      location.reload()
    }catch(e){
      if(first&&e instanceof ApiError&&e.status===403){
        const who=await api<{setup:boolean}>('who',undefined,AbortSignal.timeout(15000)).catch(()=>null)
        if(who&&!who.setup){location.reload();return}
      }
      setError(e instanceof ApiError?e.message:'Sign-in could not be confirmed. Reload to check the session.')
      setBusy(false)
    }
  }
  return <main className="auth">
    <div className="stack">
      <div className="brand"><Activity/>PingDesk</div>
      <form className="panel" onSubmit={submit}>
        <h1>{first?'Create the first administrator':'Sign in to PingDesk'}</h1>
        {location.protocol==='http:'&&<p className="connection"><ShieldAlert/>HTTP is unencrypted. Sign in only on a trusted network.</p>}
        <label>{first?'Administrator username':'Username'}
          <input name="name" required autoFocus autoComplete="username" maxLength={48}
            pattern={first?'[a-zA-Z0-9._\\-]{1,48}':undefined}
            title={first?'Use letters, numbers, dots, underscores or hyphens.':undefined}/>
        </label>
        <label>Password
          <input name="password" type="password" required autoComplete={first?'new-password':'current-password'}
            minLength={first?12:undefined} maxLength={first?256:undefined}/>
        </label>
        {first&&<><small>Use at least 12 characters.</small><label>Confirm password
          <input name="again" type="password" autoComplete="new-password" required/>
        </label></>}
        {error&&<Feedback error={error}/>}
        <button className="primary" disabled={busy}>{first?'Create account':'Sign in'}<ArrowRight/></button>
      </form>
    </div>
  </main>
}

// 所有提交、推送和构建仅在临时仓库和本地模拟服务中运行。
const fs = require('node:fs')
const path = require('node:path')
const http = require('node:http')
const { execFile, execFileSync } = require('node:child_process')
const run = require('node:util').promisify(execFile)
const root = fs.mkdtempSync(path.join(__dirname, 'delivery-'))
const repo = path.join(root,'repo')
const env = {...process.env, CODEX_HOME: root, GIT_CONFIG_GLOBAL:'NUL', GIT_CONFIG_NOSYSTEM:'1', GIT_ALLOW_PROTOCOL:'file'}
const git = (...args) => execFileSync('git',args,{env,windowsHide:true,cwd:repo})
let builds=0,crumbs=0,denied=0,expired=0,invalid=0,accepted=0
const service=http.createServer((req,res)=>{
  const address=new URL(req.url,'http://localhost')
  const url=decodeURIComponent(address.pathname)
  const tree=address.searchParams.get('tree')||''
  const reply=value=>{res.setHeader('Content-Type','application/json');res.end(JSON.stringify(value))}
  if(req.headers.authorization!=='Basic '+Buffer.from('demo-user:sample-pass').toString('base64')){
    invalid++
    return res.writeHead(401).end()
  }
  if(url==='/api/json'){
    if(!tree.startsWith('views[')||tree.includes('jobs'))return res.writeHead(400).end()
    res.setHeader('Set-Cookie','SESSION=first; Path=/')
    return reply({views:[{name:'上海技术物理所达梦开发环境'},{name:'金轮 机电'},{name:'空视图'},{name:'all',_class:'hudson.model.AllView'}]})
  }
  if(url.startsWith('/view/')){
    if(!tree.startsWith('jobs[')||req.headers.cookie!=='SESSION=first')return res.writeHead(400).end()
    if(url==='/view/金轮 机电/api/json')return reply({jobs:[{name:'team',jobs:[{name:'app',_class:'project'}]},{name:'停用',buildable:false}]})
    if(url==='/view/上海技术物理所达梦开发环境/api/json')return reply({jobs:[{name:'app',fullName:'frontend/app'},{name:'api',fullName:'backend/api'}]})
    if(url==='/view/空视图/api/json')return reply({jobs:[]})
    return res.writeHead(400).end()
  }
  if(url==='/crumbIssuer/api/json'){
    crumbs++
    if(req.headers.cookie==='SESSION=first')return res.writeHead(403).end()
    if(req.headers.cookie)return res.writeHead(400).end()
    res.setHeader('Set-Cookie','SESSION=fake; Path=/')
    return reply({crumbRequestField:'Jenkins-Crumb',crumb:'sample'})
  }
  if(url==='/job/team/job/app/build' && req.method==='POST'){
    if(!builds && (req.headers['jenkins-crumb']!=='sample' || req.headers.cookie!=='SESSION=fake'))return res.writeHead(403).end()
    res.writeHead(201,{Location:'/queue/item/'+(81+builds++)+'/'}).end()
    return
  }
  if(url==='/job/denied/build' && req.method==='POST'){denied++;return res.writeHead(403).end()}
  if(url==='/job/proxied/build' && req.method==='POST')return res.writeHead(202,{Location:'/jenkins/queue/item/34244/?view=all'}).end()
  if(url==='/job/lost/build' && req.method==='POST'){accepted++;return res.writeHead(201).end()}
  if(url==='/job/lost/api/json')return reply({inQueue:true,queueItem:{id:88,why:'等待可用节点',inQueueSince:10001000,actions:[{causes:[{userId:'demo-user'}]}]},
    builds:[{number:57,queueId:89,timestamp:10003000,actions:[{lastBuiltRevision:{SHA1:'other'}}]},
      {number:56,queueId:88,timestamp:10002000,actions:[{lastBuiltRevision:{SHA1:'match'}}]}]})
  if(url==='/job/lost/56/api/json')return reply({number:56,queueId:88,building:true,result:'SUCCESS',timestamp:10002000,estimatedDuration:80000,duration:0})
  if(url==='/job/lost/56/logText/progressiveText'){
    const offset=Number(address.searchParams.get('start'))
    const part=offset===0?'中文\n':offset===7?'token=sample\n':''
    res.setHeader('X-Text-Size',offset+Buffer.byteLength(part));return res.end(part)
  }
  if(url==='/queue/item/81/api/json'){
    if(req.headers.cookie==='SESSION=fake'){expired++;return res.writeHead(302,{Location:'/login'}).end()}
    res.setHeader('Set-Cookie','SESSION=renewed; Path=/')
    return reply({id:81,executable:{number:137}})
  }
  if(url==='/queue/item/84/api/json')return reply({id:84,cancelled:true})
  if(url==='/job/team/job/app/137/api/json'){
    if(req.headers.cookie!=='SESSION=renewed')return res.writeHead(400).end()
    return reply({number:137,queueId:81,building:false,result:'SUCCESS'})
  }
  if(url==='/job/team/job/app/138/api/json')return reply({number:138,queueId:82,building:false,result:'FAILURE'})
  if(url==='/job/team/job/app/138/consoleText')return res.end('failure\ntoken=sample')
  if(url.startsWith('/job/') && url.endsWith('/api/json'))return reply({
    buildable:true,inQueue:url.includes('queued'),builds:[{number:139,queueId:83,building:url.includes('busy')}],
    property:url.includes('params')?[{parameterDefinitions:[{name:'name'}]}]:[]
  })
  res.writeHead(404).end()
})
async function test(){
  fs.writeFileSync(path.join(root,'.fixture'),'')
  fs.mkdirSync(repo)
  git('init','--bare','-b','main',path.join(root,'remote.git'))
  git('init','-b','main')
  git('config','user.name','Demo')
  git('config','user.email','test@example.invalid')
  git('commit','--allow-empty','-m','fixture')
  git('remote','add','origin',path.join(root,'remote.git'))
  git('push','-u','origin','main')
  await new Promise(resolve=>service.listen(0,'127.0.0.1',resolve))
  const result=await run(path.join(__dirname,'..','bin','Check.exe'),['delivery-check','http://127.0.0.1:'+service.address().port,root],{env,windowsHide:true,timeout:process.env.TASKCENTER_SLOW_CI==='1'?300000:90000})
  console.log(result.stdout)
  if(builds!==2 || accepted!==1 || crumbs!==2 || expired!==1 || denied!==1 || invalid!==1)throw new Error('构建或认证请求次数不符 '+JSON.stringify({builds,crumbs,expired,denied,invalid,accepted}))
}
test().catch(e=>{console.error(e.stdout,e.stderr||e.message);process.exitCode=1}).finally(()=>{
  service.close()
  const dir=fs.realpathSync(root)
  if(path.dirname(dir)===fs.realpathSync(__dirname) && /^delivery-[a-zA-Z0-9]+$/.test(path.basename(dir)))fs.rmSync(dir,{recursive:true,maxRetries:3})
})

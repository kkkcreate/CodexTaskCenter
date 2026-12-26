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
let builds=0,crumbs=0
const service=http.createServer((req,res)=>{
  const url=new URL(req.url,'http://localhost').pathname
  const reply=value=>{res.setHeader('Content-Type','application/json');res.end(JSON.stringify(value))}
  if(req.headers.authorization!=='Basic '+Buffer.from('demo-user:sample-pass').toString('base64'))return res.writeHead(401).end()
  if(url==='/api/json')return reply({jobs:[{name:'team',jobs:[{name:'app',_class:'project'}]}]})
  if(url==='/crumbIssuer/api/json'){
    crumbs++
    res.setHeader('Set-Cookie','SESSION=fake; Path=/')
    return reply({crumbRequestField:'Jenkins-Crumb',crumb:'sample'})
  }
  if(url==='/job/team/job/app/build' && req.method==='POST'){
    if(!builds && (req.headers['jenkins-crumb']!=='sample' || req.headers.cookie!=='SESSION=fake'))return res.writeHead(403).end()
    res.writeHead(201,{Location:'/queue/item/'+(81+builds++)+'/'}).end()
    return
  }
  if(url==='/queue/item/81/api/json')return reply({id:81,executable:{number:137}})
  if(url==='/queue/item/84/api/json')return reply({id:84,cancelled:true})
  if(url==='/job/team/job/app/137/api/json')return reply({number:137,queueId:81,building:false,result:'SUCCESS'})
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
  const result=await run(path.join(__dirname,'..','bin','Check.exe'),['delivery-check','http://127.0.0.1:'+service.address().port,root],{env,windowsHide:true,timeout:90000})
  console.log(result.stdout)
  if(builds!==2 || crumbs!==1)throw new Error('构建次数或凭据请求次数不符')
}
test().catch(e=>{console.error(e.stdout,e.stderr||e.message);process.exitCode=1}).finally(()=>{
  service.close()
  const dir=fs.realpathSync(root)
  if(path.dirname(dir)===fs.realpathSync(__dirname) && /^delivery-[a-zA-Z0-9]+$/.test(path.basename(dir)))fs.rmSync(dir,{recursive:true,maxRetries:3})
})

// 只在临时目录构造测试库，用当前 Node.js 内置的 SQLite 验证筛选逻辑。
const fs = require('node:fs')
const path = require('node:path')
const { DatabaseSync } = require('node:sqlite')
const { randomUUID } = require('node:crypto')
const { execFileSync } = require('node:child_process')
const http = require('node:http')
const { promisify } = require('node:util')
const exec = promisify(require('node:child_process').execFile)
const check = path.resolve(__dirname, '..', 'bin', 'Check.exe')
async function main() {
const folder = fs.mkdtempSync(path.join(__dirname, 'fixture-'))
const state = new DatabaseSync(path.join(folder, 'state_5.sqlite'))
const history = new DatabaseSync(path.join(folder, 'thread_history_1.sqlite'))
const now = Math.floor(Date.now() / 1000)
try {
  history.exec('CREATE TABLE thread_turns (thread_id,turn_id,status,started_at INTEGER,completed_at INTEGER,rollout_ordinal INTEGER)')
  history.exec('CREATE TABLE thread_items (thread_id,turn_id,item_type,item_json,rollout_ordinal INTEGER)')
  state.exec('CREATE TABLE thread_read_receipts (thread_id,last_published_turn,first_unread_turn)')
  state.exec("CREATE TABLE projects (id,name,updated_at_ms); CREATE TABLE project_roots (project_id,path); CREATE TABLE threads (id,name,title,cwd,updated_at INTEGER,project_id,archived INTEGER,source,agent_role);")
  state.prepare('INSERT INTO projects VALUES (?,?,?)').run(1, '示例项目', now)
  state.prepare('INSERT INTO project_roots VALUES (?,?)').run(1,'D:\\code\\sample')
  function add(status, age, archived = 0, source = 'vscode') {
    const id = randomUUID()
    state.prepare('INSERT INTO threads VALUES (?,?,?,?,?,?,?,?,?)').run(id, '新标题', '旧标题', '\\\\?\\D:\\code\\sample', now-age, null, archived, source, null)
    const turn = history.prepare('INSERT INTO thread_turns VALUES (?,?,?,?,?,?)')
    turn.run(id, randomUUID(), 'inProgress', now-age-300, null, 1)
    if(status === 'inProgress' && age === 20) turn.run(id, randomUUID(), 'completed', now-age-500, now-age-305, 0)
    const latest = randomUUID()
    turn.run(id, latest, status, now-age, status === 'inProgress' ? null : now-age+1, 2)
    if (status === 'completed') state.prepare('INSERT INTO thread_read_receipts VALUES (?,?,?)').run(id,latest,age===91000 ? latest : null)
    const item=history.prepare('INSERT INTO thread_items VALUES (?,?,?,?,?)')
    if (age===4000 || age===20) item.run(id,latest,'agentMessage',JSON.stringify({questions:[{options:['A','B']}]}),3)
    if (age===20) item.run(id,latest,'userMessage','{}',4)
    if (age===31) item.run(id,latest,'commandExecution',JSON.stringify({status:'waitingOnApproval'}),3)
  }
  add('completed', 10)
  add('inProgress', 20)
  add('interrupted', 60)
  add('inProgress', 4000)
  add('inProgress', 60, 1)
  add('completed', 3, 1)
  add('completed', 5, 0, '{"subagent":{}}')
  add('inProgress', 60, 0, '{"subagent":{}}')
  add('completed', 90000)
  add('completed', 91000)
  add('inProgress', 31)
  add('inProgress', 800000)
  state.exec("ALTER TABLE threads ADD COLUMN originator TEXT")
  history.exec("ALTER TABLE thread_items ADD COLUMN item_id TEXT")
  const flow=history.prepare("INSERT INTO thread_items VALUES (?,?, 'commandExecution',?, ?, ?)")
  for(let i=0;i<357;i++)flow.run("11111111-1111-1111-1111-111111111111","test","{\"status\":\"completed\"}",i,"step-"+i)
  const events=history.prepare("INSERT INTO thread_items VALUES ('22222222-2222-2222-2222-222222222222',?,?,?,?,?)")
  const event=(n,type,content,turn='turn-a')=>events.run(turn,type,JSON.stringify(content),n,'item-'+n)
  const edit=(n,path,diff,status='completed',turn)=>event(n,'fileChange',{status,changes:[{path,kind:{type:'update'},diff}]},turn)
  edit(1,'src/main.js','@@ -1,1 +1,2 @@\n-old\n+first\n+second')
  event(2,'agentMessage',{phase:'commentary',text:'处理中'})
  event(3,'userMessage',{content:[{type:'text',text:'继续'}]})
  edit(4,'src/MAIN.js','@@ -2,1 +2,1 @@\n-second\n+changed')
  edit(5,'src/skip.js','@@ -1 +1 @@\n-1\n+2','failed')
  edit(6,'src/other.js','@@ -1 +1 @@\n-1\n+2','completed','turn-b')
  event(7,'commandExecution',{status:'completed',command:'adeck start',aggregatedOutput:'Open: http://localhost:27319/html/DEMO\nArtifact: html/preview'})
  event(8,'agentMessage',{phase:'final_answer',text:'本轮完成'})
  execFileSync(check, ['fixture'], {env: {...process.env, CODEX_HOME: folder}, stdio:'inherit'})
  let pageFailures=2, pickFailures=1
  // 构造超过 16 MiB 的图像，验证缩略图和原图分别解码。
  const wide=Buffer.alloc(54+2560*2304*3,0x55)
  wide.fill(0,0,54)
  wide.write('BM')
  wide.writeUInt32LE(wide.length,2)
  wide.writeUInt32LE(54,10)
  wide.writeUInt32LE(40,14)
  wide.writeInt32LE(2560,18)
  wide.writeInt32LE(2304,22)
  wide.writeUInt16LE(1,26)
  wide.writeUInt16LE(24,28)
  for(let i=54;i<wide.length;i+=6)wide[i]=0xff
  const recorded=[]
  let savedCopy=null
  const editable={id:'10002',name:'本人待办',owner:{name:'demo'},jql:'status in ("In Progress", Reopened, "To Do") AND resolution = Unresolved AND assignee in (demo) ORDER BY priority DESC, updated DESC'}
  let product="否", release=[{value:"前端"}]
  let resumedBuilds=0
  const server=http.createServer(async(req,res)=>{
    const url=new URL(req.url,'http://localhost')
    if(req.headers.authorization!=='Basic '+Buffer.from('demo:demo').toString('base64')) {
      res.writeHead(403).end();return
    }
    if(url.pathname.startsWith('/resume-ci/')){
      const send=data=>res.writeHead(200,{'Content-Type':'application/json'}).end(JSON.stringify(data))
      if(req.method==='POST' && url.pathname==='/resume-ci/job/repair/build'){
        resumedBuilds++
        return res.writeHead(201,{Location:'/resume-ci/queue/item/502/'}).end()
      }
      if(url.pathname==='/resume-ci/job/repair/api/json')return send({buildable:true,inQueue:false,builds:[],lastBuild:{number:137,building:false}})
      if(url.pathname==='/resume-ci/queue/item/502/api/json')return send({id:502,executable:{number:138}})
      if(url.pathname==='/resume-ci/job/repair/138/api/json')return send({number:138,queueId:502,building:false,result:'SUCCESS'})
      if(url.pathname==='/resume-ci/job/repair/138/logText/progressiveText'){
        const log='Started by user demo\nRunning as SYSTEM\nBuilding in workspace /var/jenkins_home/workspace/demo-web\nFetching upstream changes from origin\nChecking out Revision 5d79ab8 (origin/main)\n\n+ pnpm install --frozen-lockfile\nAlready up to date\n+ pnpm run build\n项目构建完成\nFinished: SUCCESS'
        return res.writeHead(200,{'Content-Type':'text/plain; charset=utf-8','X-Text-Size':Buffer.byteLength(log)}).end(log)
      }
      return res.writeHead(404).end()
    }
    const png=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/l1sAAAAASUVORK5CYII=','base64')
    if(req.method==='GET' && url.pathname.endsWith('/secure/attachment/557/wide.bmp')){
      res.writeHead(200,{'Content-Type':'image/bmp','Content-Length':wide.length}).end(wide);return
    }
    if(req.method==='GET' && (url.pathname.endsWith('/secure/thumbnail/557/wide.bmp')||url.pathname.endsWith('/secure/attachment/555/demo.png')||url.pathname.endsWith('/jira/plugins/servlet/jeditor_file_provider'))){
      res.writeHead(200,{'Content-Type':'image/png','Content-Length':png.length}).end(png);return
    }
    if(req.method==='GET' && url.pathname.endsWith('/secure/attachment/556/report.txt')){
      res.writeHead(200,{'Content-Type':'text/plain'}).end('test attachment');return
    }
    if(req.method==='GET' && url.pathname.endsWith('/browse/APP-102')){
      return res.writeHead(200,{'Content-Type':'text/html; charset=utf-8'}).end(
        '<ul class="property-list" id="issuedetails">'+
        '<li class="item"><strong class="name">类型:</strong><span class="value" id="type-val">任务</span></li>'+
        '<li class="item item-right"><strong class="name">状态:</strong><span class="value" id="status-val">处理中</span><span>查看工作流</span></li>'+
        '<li class="item new"><strong class="name">优先级：</strong><span id="priority-val" class="value">High</span></li>'+
        '<li class="item item-right"><strong class="name">解决结果:</strong><span id="resolution-val" class="value">未解决</span></li>'+
        '<li class="item full-width"><div id="wrap-labels"><strong>标签:</strong><div class="labels-wrap value"><ul><li>前端</li></ul></div></div></li>'+
        '<li class="item hidden"><strong>隐藏字段:</strong>无</li>'+
        '<li class="item"><strong>验收环境：</strong><span id="customfield_90001-val" class="value">开发环境</span></li></ul>')
    }
    if(url.pathname.includes('/browse/'))return res.writeHead(404).end()
    const route=url.pathname.split('/rest/api/2/')[1]
    const reply=body=>res.writeHead(200,{'Content-Type':'application/json'}).end(JSON.stringify(body))
    if(req.method!=='GET'){
      let text=''
      for await(const part of req)text+=part
      const data=JSON.parse(text)
      if(req.method==='POST' && route==='filter' && data.name==='副本' && data.favourite===true && data.sharePermissions?.length===0 && data.jql===editable.jql){
        savedCopy={id:'10003',name:data.name,jql:data.jql,owner:{name:'demo'}}
        return reply(savedCopy)
      }
      if(req.method==='PUT' && route==='filter/10002' && Object.keys(data).join()==='jql' && data.jql==='status in (127) AND assignee in ("demo") AND resolution is EMPTY ORDER BY priority DESC, updated DESC'){
        editable.jql=data.jql
        return reply(editable)
      }
      if(req.method==='POST' && route==='issue/APP-101/comment' && data.body==='模拟备注'){
        recorded.push('comment')
        res.writeHead(201,{'Content-Type':'application/json'}).end('{"id":"999"}');return
      }
      if(req.method==='PUT' && route==='issue/APP-101' && data.fields?.customfield_11311?.id==='101' && Object.keys(data.fields).length===1){product='是';recorded.push('product')}
      else if(req.method==='PUT' && route==='issue/APP-101' && data.fields?.customfield_12707?.map(x=>x.id).join(',')==='301,302' && Object.keys(data.fields).length===1){release=[{value:'前端'},{value:'后端'}];recorded.push('release')}
      else if(req.method==='POST' && route==='issue/APP-101/transitions' && data.transition?.id==='22' && data.fields?.resolution?.id==='1')recorded.push('move')
      else if(req.method==='PUT' && route==='issue/APP-101/assignee' && data.name==='tester')recorded.push('assign')
      else if(req.method==='PUT' && route==='issue/APP-101/assignee' && data.name==='-1')recorded.push('auto')
      else if(req.method==='PUT' && route==='issue/APP-101/assignee' && data.name===null)recorded.push('none')
      else if(req.method==='PUT' && route==='issue/APP-101' && data.fields?.description?.includes('内联说明') && data.fields.description.includes('<img ') && data.fields.description.includes('<table>') && Object.keys(data.fields).length===1)recorded.push('description')
      else if(req.method==='PUT' && route==='issue/APP-101' && data.fields?.summary==='模拟修改概要' && data.fields?.priority?.id==='2' && Object.keys(data.fields).length===2)recorded.push('edit')
      else {res.writeHead(400,{'Content-Type':'application/json'}).end('{"errorMessages":["不允许该操作"]}');return}
      res.writeHead(204).end();return
    }
    if(route==='project')return reply([{key:'APP',name:'示例项目'},{key:'NEW',name:'新项目'}])
    if(route==='status')return reply([{id:'23',name:'处理中'},{id:'127',name:'待办'},{id:'17',name:'重新打开'}])
    if(route==='issuetype')return reply([{id:'14',name:'故事',subtask:false},{id:'16',name:'任务',subtask:false},{id:'28',name:'子任务',subtask:true}])
    if(route==='resolution')return reply([{id:'7',name:'已修复'}])
    if(route==='user/search')return reply([{name:'test.user',displayName:'测试用户'}])
    if(route==='myself')return reply({displayName:'模拟账号',name:'demo'})
    if(route==='filter/favourite')return reply([{name:'待办',id:'10001',owner:{name:'demo'}},{name:'他人共享',id:'10007',owner:{name:'other'}},editable].concat(savedCopy?[savedCopy]:[]))
    if(route==='filter/10002')return reply(editable)
    if(route==='user/assignable/search' && url.searchParams.get('issueKey')==='APP-101' ) {
      const term=url.searchParams.get('username')
      const user={displayName:'示例测试',name:'tester',emailAddress:'tester@example.invalid',active:true}
      return reply(term===''?[{displayName:'模拟账号',name:'demo',active:true},user]:term==='测试'?[user,{name:'old',active:false}]:[])
    }
    if(route==='issue/APP-101/editmeta')return reply({fields:{summary:{operations:['set']},description:{operations:['set']},customfield_11311:{name:'是否为产品功能',schema:{type:'option'},operations:['set'],allowedValues:[{id:'101',value:'是'},{id:'102',value:'否'}]},customfield_12707:{name:'发布内容清单',schema:{type:'array'},operations:['set'],allowedValues:[{id:'301',value:'前端'},{id:'302',value:'后端'}]},priority:{operations:['set'],allowedValues:[{name:'Highest',id:'1'},{name:'High',id:'2'},{name:'Medium',id:'3'},{name:'Low',id:'4'},{name:'Lowest',id:'5'}]}}})
    if(route==='issue/APP-101/transitions')return reply({transitions:[{id:'1',name:'待办',to:{name:'待办'}},{id:'2',name:'处理中',to:{name:'处理中'}},{id:'3',name:'开发环境-待验证',to:{name:'待验收'}},{id:'4',name:'关闭',to:{name:'已关闭'}},{id:'22',name:'完成',to:{name:'已解决'},fields:{resolution:{name:'解决结果',required:true,allowedValues:[{id:'1',name:'已修复'}]}}}]})
    const offset=Number(url.searchParams.get('startAt')||0)
    const author={name:'demo',displayName:'示例用户'}
    const issue={key:'APP-'+(route.endsWith('102')?102:101+offset),fields:{summary:offset?'优化批量导入失败时的提示':'修复表格筛选切换后丢失选中行的问题',project:{key:'APP',name:'示例项目'},issuetype:{name:'缺陷'},status:{name:'处理中',statusCategory:{key:'indeterminate'}},priority:{name:'Highest'},reporter:author,assignee:{name:'demo',displayName:'示例开发'},updated:'2026-12-23T09:10:00',created:'2026-12-22T10:10:00',customfield_11311:{value:product},customfield_12707:release,components:[{name:'物料管理'}],labels:['V3.3性能测试','前端'],description:'<p>示例需求 · 保留表格已选项</p><p>切换筛选条件后返回，检查原有勾选状态。</p><ul><li>仍保持勾选</li></ul><table><tr><td>操作</td><td>结果</td></tr></table><script>hiddenScript</script><img src="/jira/secure/attachment/555/demo.png" alt="demo.png"/>',comment:{comments:[{id:'31',body:'<p>示例：请覆盖<strong>跨页选择</strong>。</p><img src="/jira/secure/thumbnail/555/demo.png" alt="demo.png"/>',author,created:'2026-12-23T09:10:00'}],total:2},worklog:{total:1,worklogs:[{id:'32',author,comment:'<b>复现问题</b>',timeSpent:'1h 20m',started:'2026-12-23T08:00:00'}]},attachment:[{filename:'demo.png',id:'555',mimeType:'image/png',size:png.length,content:'/jira/secure/attachment/555/demo.png'},{filename:'report.txt',id:'556',size:15,content:'/jira/secure/attachment/556/report.txt'}]},names:{customfield_11311:'是否为产品功能',customfield_12707:'发布内容清单'},changelog:{total:1,histories:[{id:'33',author,created:'2026-12-22T18:15:00',items:[{field:'status',fromString:'待办',toString:'处理中'}]}]},renderedFields:{description:'<p>示例需求&nbsp;·&nbsp;保留表格已选项</p><img src="/jira/secure/attachment/555/demo.png" alt="demo.png"/><ol><li>在物料表格中勾选行。</li><li>切换筛选条件后返回。</li><li>恢复之前的选中项，保留原有顺序。</li></ol><table><tr><th>场景</th><th>期望结果</th></tr><tr><td>返回原筛选条件</td><td>仍保持勾选</td></tr></table><script>hiddenScript</script>'}}
    if(route==='issue/APP-102'){
      issue.fields.summary='核对批量导入的校验提示'
      issue.fields.subtasks=[
        {key:'APP-101',fields:{summary:'修复表格筛选切换后丢失选中行的问题',status:{name:'处理中'}}},
        {key:'APP-103',fields:{summary:'部署新版本的图纸服务',status:{name:'待办'},assignee:null}},
        {key:'APP-101'},{key:'APP-102'},{key:'?'}
      ]
      issue.fields.description='导入时需要区分空行和必填项缺失。'
      issue.renderedFields.description='<p>'+issue.fields.description+'</p>'
      issue.fields.attachment=[]
      issue.fields.comment={comments:[],total:0}
    }
    if(issue.key==='APP-101'){
      const target={key:'APP-102',fields:{summary:'核对批量导入的校验提示',priority:{name:'High'},status:{name:'处理中'},issuetype:{name:'任务'}}}
      issue.fields.parent=target
      const type={outward:'blocks',inward:'is blocked by'}
      issue.fields.issuelinks=[{type,outwardIssue:target},{type,inwardIssue:{...target,key:'APP-103'}},{type,inwardIssue:{key:'?'}}]
    }
    if(route==='search' && url.searchParams.get('jql')==='key in (APP-101)'){
      return reply({issues:[{key:'APP-101',fields:{assignee:{displayName:'示例开发'}}}],total:1,startAt:0,maxResults:50})
    }
    if(route==='search' && url.searchParams.get('jql')==='key = APP-991'){
      return reply({issues:[{key:'APP-991',fields:{status:{id:'991',name:'开发验收完成'},assignee:null}}],total:1,startAt:0,maxResults:1})
    }
    if(route==='search' && url.searchParams.get('jql')==='status in ("待办")'){
      res.writeHead(400,{'Content-Type':'application/json'}).end('{"errorMessages":["status 域中没有此值"]}')
      return
    }
    if(route==='search' && url.searchParams.get('maxResults')==='10'){
      if(url.searchParams.get('jql')==='invalidPickQuery' && pickFailures-- > 0){
        res.writeHead(503).end()
        return
      }
      if(offset===10 && pageFailures-- > 0){
        await new Promise(resolve=>setTimeout(resolve,90))
        res.writeHead(503).end()
        return
      }
      const issues=Array.from({length:Math.min(10,67-offset)},(_,i)=>({...issue,key:'APP-'+(offset+101+i)}))
      return reply({issues,total:67,startAt:offset,maxResults:10})
    }
    if(route==='search')return reply({issues:[issue],total:2,startAt:offset,maxResults:1})
    if(route==='issue/APP-101/comment'||route==='issue/APP-102/comment')return reply({comments:[{id:'50',author,created:'2026-12-23T09:20:00',body:'&lt;p&gt;示例：还要检查空数据。&lt;/p&gt;'}],total:2,startAt:offset})
    if(/^issue\/APP-10[12]$/.test(route) && url.searchParams.get('expand')?.includes('changelog'))return reply(issue)
    res.writeHead(404).end()
  })
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve))
  try {
    const result=await exec(check,['integration','http://127.0.0.1:'+server.address().port+'/jira'],{env:{...process.env,CODEX_HOME:folder},windowsHide:true,timeout:process.env.TASKCENTER_SLOW_CI==='1'?540000:225000})
    console.log(result.stdout)
    if(resumedBuilds!==1)throw new Error('修复后的部署触发次数不正确 '+resumedBuilds)
    if(recorded.join(',')!=='product,release,description,comment,move,assign,auto,none,edit')throw new Error('模拟 Jira 写入次数或字段错误 '+recorded.join(','))
  } finally {server.close()}
} finally {
  history.close()
  state.close()
  const real=fs.realpathSync(folder)
  if (path.dirname(real)===fs.realpathSync(__dirname) && /^fixture-[a-zA-Z0-9]+$/.test(path.basename(real))) fs.rmSync(real,{recursive:true,maxRetries:3})
}
}
main().catch(err=>{console.error(err.stdout,err.stderr||err.message);process.exitCode=1})

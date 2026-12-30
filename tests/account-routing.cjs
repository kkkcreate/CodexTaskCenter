// 真实应用会话连接本地模拟服务，断言切换前后的地址、密钥、消息次数与历史。
const assert = require("node:assert/strict")
const http = require("node:http")
const path = require("node:path")
const { spawn } = require("node:child_process")
const turns = []
const server = http.createServer((req, res) => {
    const match = /^\/a([12])\/(models|responses)$/.exec(req.url)
    if (!match || req.headers.authorization !== "Bearer mock-key-" + match[1]) {
        res.writeHead(401).end()
        return
    }
    if (match[2] === "models") {
        res.writeHead(200, { "content-type": "application/json" })
        res.end(JSON.stringify({ data: [{id:"text-embedding-sample"}, { id: "gpt-5." + match[1] }] }))
        return
    }
    if (req.method === "GET") {
        res.writeHead(400).end("Bad Request")
        return
    }
    let body = ""
    req.on("data", data => body += data)
    req.on("end", () => {
        assert.equal(req.method, "POST")
        assert.equal(JSON.parse(body).model, "gpt-5." + match[1])
        turns.push([match[1], body.includes("first-message-probe"), body.includes("next-message")])
        res.writeHead(200, { "content-type": "text/event-stream" })
        const id = "resp_" + match[1]
        for (const msg of [
            { type: "response.created", response: { id } },
            { type: "response.output_item.done", item: { type: "message", role: "assistant", id: "msg_" + match[1], content: [{ type: "output_text", text: "ok" }] } },
            { type: "response.completed", response: { id, status: "completed" } }
        ]) res.write("event: " + msg.type + "\ndata: " + JSON.stringify(msg) + "\n\n")
        res.end()
    })
})
server.listen(0, "127.0.0.1", () => {
    const fs = require("node:fs")
    const dir = fs.mkdtempSync(path.join(require("node:os").tmpdir(), "cc-switch-sample-"))
    const file = path.join(dir, "cc-switch.db")
    const db = new (require("node:sqlite").DatabaseSync)(file)
    db.exec("CREATE TABLE providers (id TEXT, app_type TEXT, name TEXT, settings_config TEXT, is_current INTEGER, sort_index INTEGER)")
    const insert = db.prepare("INSERT INTO providers VALUES (?, ?, ?, ?, ?, ?)")
    for (let i = 1; i <= 5; i++) {
        const config = [
            'model_provider = "example"',
            'model = "gpt-5.' + i + '"',
            '[model_providers.example]',
            'base_url = "http://127.0.0.1:' + server.address().port + '/a' + i + '"',
            'wire_api = "' + (i === 3 ? "chat" : "responses") + '"'
        ].join("\n")
        const record = { config, auth: i === 4 ? {} : { OPENAI_API_KEY: "mock-key-" + i } }
        insert.run("id'" + i, i === 5 ? "claude" : "codex", "测试 " + i, JSON.stringify(record), Number(i === 1), i)
    }
    db.close()
    const child = spawn(path.join(__dirname, "../bin/Check.exe"), ["account-route", String(server.address().port)],
        { windowsHide: true, stdio: "inherit", env: { ...process.env, NO_PROXY: "127.0.0.1,localhost", TASKCENTER_CC_FIXTURE: file } })
    child.on("exit", code => {
        server.close()
        fs.unlinkSync(file)
        fs.rmdirSync(dir)
        assert.equal(code, 0)
        assert.deepEqual(turns, [["1", true, false], ["2", true, true]])
        console.log("通过 两个账号分别请求一次、地址和密钥匹配且保留原对话上下文")
    })
})

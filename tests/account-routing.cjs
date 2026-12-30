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
        res.end(JSON.stringify({ data: [{ id: "demo" }] }))
        return
    }
    if (req.method === "GET") {
        res.writeHead(426).end()
        return
    }
    let body = ""
    req.on("data", data => body += data)
    req.on("end", () => {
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
    const child = spawn(path.join(__dirname, "../bin/Check.exe"), ["account-route", String(server.address().port)],
        { windowsHide: true, stdio: "inherit" })
    child.on("exit", code => {
        server.close()
        assert.equal(code, 0)
        assert.deepEqual(turns, [["1", true, false], ["2", true, true]])
        console.log("通过 两个账号分别请求一次、地址和密钥匹配且保留原对话上下文")
    })
})

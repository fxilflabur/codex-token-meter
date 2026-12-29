"""Check installation without sending a prompt or opening a new chat."""
import json
import os
import queue
import subprocess
import threading

app = subprocess.Popen(["codex", "app-server", "--listen", "stdio://"], stdin=subprocess.PIPE,
                       stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, encoding="utf-8")
inbox = queue.Queue()

def pump():
    for line in app.stdout:
        inbox.put(json.loads(line))
    inbox.put(None)

threading.Thread(target=pump, daemon=True).start()

def rpc(i, method, params=None):
    msg = {"method": method}
    if i:
        msg["id"] = i
    if params is not None:
        msg["params"] = params
    app.stdin.write(json.dumps(msg) + "\n")
    app.stdin.flush()
    if not i:
        return
    while True:
        reply = inbox.get(timeout=25)
        if reply is None:
            raise RuntimeError("app-server closed")
        if reply.get('id') == i:
            if 'error' in reply:
                raise RuntimeError(str(reply['error'])[:220])
            return reply['result']

try:
    rpc(1, 'initialize', {'clientInfo': {'name':'token_meter_check','version':'1.0.0'},
                           'capabilities': {'experimentalApi': True}})
    rpc(None, 'initialized')
    inventory = rpc(2, 'mcpServerStatus/list', {'detail':'toolsAndAuthOnly', 'serverName':'token_meter'})
    matches = [row for row in inventory['data'] if 'meter' in row['name']]
    for row in matches:
        print("server",row['name'],row.get('pluginId'),row.get('serverInfo'),list(row.get('tools', {})),
              "error",row.get('toolsError'),flush=True)
    skills = rpc(3, 'skills/list', {'cwds':[os.getcwd()], 'forceReload':True})
    found=[(s['name'],s.get('enabled')) for group in skills['data'] for s in group['skills'] if 'token-meter' in s['name']]
    print('skills',found)
    assert found and found[0][1]
    assert any({'set_meter_visible','get_meter_stats'} <= set(row['tools']) for row in matches)
finally:
    app.stdin.close()
    try:
        app.wait(timeout=8)
    except subprocess.TimeoutExpired:
        app.terminate()
        app.wait(timeout=5)

"""Deterministic Windows runner tests. Test data is local and does not start a model."""
from pathlib import Path
from tempfile import TemporaryDirectory
import json
import datetime
import os
import sqlite3
import subprocess
import unittest

EXE = Path(__file__).resolve().parents[1] / "token-meter/bin/TokenMeter.exe"

class Meter(unittest.TestCase):
    def setUp(self):
        self.tmp = TemporaryDirectory(prefix="meter-tests-")
        home = Path(self.tmp.name)
        self.env = dict(os.environ, CODEX_HOME=str(home), CODEX_THREAD_ID="fixture")
        self.path = home / "sessions" / "fixture.jsonl"
        self.path.parent.mkdir()
        db = sqlite3.connect(home / "state_5.sqlite")
        db.execute("create table threads(id text,rollout_path text,archived int)")
        db.execute("insert into threads values('fixture', ?, 0)", (str(self.path),))
        db.commit()
        db.close()
        self.ordinal = 0
        self.turn = 'a'
        self.ev(0, "task_started", turn_id="a", model_context_window=1000)

    def tearDown(self):
        self.tmp.cleanup()

    def result(self):
        return json.loads(subprocess.check_output([EXE, "--status"], env=self.env, timeout=6))["reading"]

    def add(self,t,kind,payload):
        self.ordinal += 1
        x = dict(timestamp="2026-12-01T03:%02d:%02d.000Z" % divmod(t,60),ordinal=self.ordinal,type=kind,payload=payload)
        with self.path.open("ab") as f:
            f.write(json.dumps(x,separators=(",",":")).encode()+b"\n")

    def ev(self,t,name,**kwargs):
        self.add(t,"event_msg",dict(type=name,**kwargs))

    def record(self,t,r,inp,out,cached,reason):
        usage=dict(input_tokens=inp,output_tokens=out,cached_input_tokens=cached,
                   reasoning_output_tokens=reason,total_tokens=inp+out)
        self.add(t,"token_usage_record",dict(usage=usage,turn_token_usage=usage,response_id=r,turn_id=self.turn,thread_id="fixture"))

    def log(self,t,key,kind="message",turn="a",thread="fixture",done=False):
        db=sqlite3.connect(self.path.parents[1]/"logs_2.sqlite")
        db.execute("create table if not exists logs(ts integer,ts_nanos integer,thread_id text,target text,feedback_log_body text)")
        base=int(datetime.datetime.fromisoformat('2026-12-01T03:00:00+00:00').timestamp())
        prefix="from=\"output_item_done\"" if done else ""
        body=f'try_run_sampling_request{{turn_id={turn} model=local}}:{prefix} Output item item_type="{kind}" item_id="{key}"'
        db.execute("insert into logs values(?,?,?,?,?)",(base+int(t),int(round((t-int(t))*1e9)),thread,
                   "codex_core::stream_events_utils",body))
        db.commit()
        db.close()

    def test_stream_split_excludes_prefill_and_reasoning(self):
        self.log(2,"m")
        self.log(4,"m",done=True)
        self.add(4,"response_item",dict(type="message",id="m",role="assistant",content=[]))
        self.log(4,"r","reasoning")
        self.add(6,"response_item",dict(type="reasoning",id="r"))
        self.log(7,"c","custom_tool_call")
        self.add(10,"response_item",dict(type="custom_tool_call",encrypted_content="X"*720,id="c",input="x"*40000))
        self.record(10,"a1",400,302,240,50)
        self.ev(10,"task_complete",time_to_first_token_ms=2170)
        result=self.result()
        self.assertEqual(result["stream_state"],"estimated")
        self.assertEqual(result["displayed_rate"],"stream_estimate")
        self.assertEqual(result["estimated_stream_tok_s"],50)
        self.assertEqual(result["stream_seconds"],5)
        self.assertEqual(result["stream_intervals_tokens"],250)
        self.assertEqual(result["latest_avg_output_tok_s"],30.2)
        self.assertEqual(result["estimated_first_output_ms"],2000)
        self.assertEqual(result["completed_turn_ttft_ms"]["min"],2170)

    def test_item_id_after_large_field(self):
        self.log(1.75,"text")
        self.add(6,"response_item",dict(type="message",encrypted_content="q"*212345,
                                        status="completed",id="text",role="assistant",content=[]))
        self.record(7,"one",100,251,50,80)
        v=self.result()
        self.assertEqual(v["estimated_stream_tok_s"],40)
        self.assertEqual(v["estimated_first_output_ms"],1750)

    def test_reject_unpaired_and_ambiguous_items(self):
        self.add(7,"response_item",dict(type="message",id="m",role="assistant",content=[]))
        self.record(8,"a1",400,220,340,20)
        self.log(2,"m",turn="another")
        self.log(2,"m",thread="another")
        self.log(2,"m",done=True)
        self.assertIsNone(self.result()["estimated_stream_tok_s"])
        self.log(3,"m")
        self.assertEqual(self.result()["estimated_stream_tok_s"],49.75)
        self.log(4,"m")
        self.assertEqual(self.result()["displayed_rate"],"effective")
        self.assertIsNone(self.result()["estimated_stream_tok_s"])

    def test_short_delivery_and_wait_isolation(self):
        self.record(2,"a1",90,21,0,5)
        self.add(53,"response_item",dict(type="custom_tool_call_output"))
        self.log(54.8,"x","function_call")
        self.add(55,"response_item",dict(type="function_call",id="x"))
        self.record(55,"a2",260,110,200,10)
        v=self.result()
        self.assertEqual(v["stream_state"],"short_sample")
        self.assertEqual(v["displayed_rate"],"effective")
        self.assertEqual(v["latest_avg_output_tok_s"],55)
        self.assertEqual(v["estimated_first_output_ms"],1800)
        self.assertIsNone(v["estimated_stream_tok_s"])

    def test_no_session_data_carried_between_responses(self):
        self.log(1,"m")
        self.add(3,"response_item",dict(type="message",id="m",role="assistant",content=[]))
        self.record(3,"a1",90,101,0,0)
        self.assertEqual(self.result()["estimated_stream_tok_s"],50)
        self.add(10,"response_item",dict(type="message",id="m2",role="assistant",content=[]))
        self.record(10,"a2",200,91,90,0)
        result=self.result()
        self.assertIsNone(result["estimated_stream_tok_s"])
        self.assertIsNone(result["estimated_first_output_ms"])
        self.assertEqual(result["latest_avg_output_tok_s"],13)

    def test_boundary_duplicates_and_cache(self):
        self.record(2,"1",100,40,0,10)
        self.record(2,"1",100,40,0,10)
        self.add(20,"response_item",dict(type="custom_tool_call_output",output="x"*5200000))
        self.ev(20,"token_count",info=dict(total_token_usage=dict(output_tokens=40),last_token_usage=dict(output_tokens=40)))
        self.record(23,"2",160,120,100,20)
        self.record(25,"3",300,20,0,0)
        v=self.result()
        self.assertEqual(v['latest_avg_output_tok_s'],10)
        self.assertEqual(v['context_percent'],32)
        self.assertEqual(v['window_requests'],3)
        self.assertEqual(v['zero_cache_followups'],1)
        self.assertAlmostEqual(v['window_cache_percent'],10000/560)
        self.assertEqual(v['estimated_context_split'],dict(initial_input=100,additional_input=40,
                          reasoning_output=30,other_output=150))
        self.assertIsNone(v['completed_turn_ttft_ms'])

    def test_tool_interval_and_partial_tail(self):
        self.record(2,"1",100,40,0,10)
        self.add(52,"response_item",dict(type="function_call_output",output="ok"))
        self.record(55,"2",160,120,100,20)
        with self.path.open('ab') as f:
            f.write(b'{"timestamp":"2026-12-01T03:00:56Z","type":"token_usage_record","payload":{')
        self.assertEqual(self.result()['latest_avg_output_tok_s'],40)

    def test_compaction_and_ttft(self):
        self.record(2,"1",100,40,0,10)
        self.ev(3,"task_complete",last_agent_message="x"*180000,time_to_first_token_ms=3100)
        self.turn="b"
        self.ev(4,"task_started",turn_id="b",model_context_window=2000)
        self.add(5,"compacted",dict(replacement_history=[]))
        self.record(6,"2",200,20,0,5)
        self.ev(7,"task_complete",time_to_first_token_ms=2500)
        v=self.result()
        self.assertEqual(v["completed_turn_ttft_ms"],dict(min=2500,max=3100,recent_turns=2))
        self.assertEqual(v["window_requests"],1)
        self.assertEqual(v["context_percent"],11)
        self.assertEqual(sum(v["estimated_context_split"].values()),220)
        self.assertEqual(v["zero_cache_followups"],0)
        self.assertIsNone(v["latest_avg_output_tok_s"])

    def test_legacy(self):
        self.add(2,"response_item",dict(type="custom_tool_call_output"))
        for t in (2,3):
            self.ev(t,"token_count",info=dict(total_token_usage=dict(output_tokens=20),
                   last_token_usage=dict(input_tokens=50,output_tokens=20,reasoning_output_tokens=4)))
        v=self.result()
        self.assertEqual(v['latest_avg_output_tok_s'],10)
        self.assertEqual(v['window_requests'],1)
        self.assertIsNone(v["window_cache_percent"])

    def test_no_fabricated_values(self):
        self.add(1,"response_item",dict(type="message",text='{"type":"token_usage_record","payload":{}}'))
        v=self.result()
        self.assertEqual(v["state"],"waiting_for_usage")
        for key in ["context_percent","window_cache_percent","zero_cache_followups",
                    "latest_avg_output_tok_s","completed_turn_ttft_ms","estimated_context_split"]:
            self.assertIsNone(v[key])

if __name__=="__main__":
    unittest.main(verbosity=2)

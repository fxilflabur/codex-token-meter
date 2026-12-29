using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace TokenMeter
{
    // The system SQLite is opened READONLY. Never select messages or fall back to "last active".
    internal static partial class Sessions
    {
        const string Lib = "winsqlite3.dll";
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int len, out IntPtr stmt, IntPtr tail);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int sqlite3_bind_text16(IntPtr stmt, int i, string value, int len, IntPtr copy);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);

        public static string Find(string key, bool byId, bool side=false)
        {
            if (String.IsNullOrWhiteSpace(key)) return null;
            var home=Home();
            string dbPath = Path.Combine(home, "state_5.sqlite");
            if (!File.Exists(dbPath)) return null;
            // A new side chat inherits its parent's name. Only independent roots may match
            // the title in the main toolbar. Do not pick the most recently updated row.
            const string byName="archived=0 AND source IN ('vscode','cli','appServer') AND "+
                "(name=?1 OR (COALESCE(name,'')='' AND title=?1))";
            const string root=byName+" AND attached_thread_parent_id IS NULL";
            string sql="SELECT rollout_path,id FROM threads WHERE "+
                (byId ? "archived=0 AND id=?1" : root)+" LIMIT 2";
            IntPtr db=IntPtr.Zero, stmt=IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out db, 1, IntPtr.Zero)!=0) return null;
                if (sqlite3_prepare16_v2(db, sql, -1, out stmt, IntPtr.Zero)!=0)
                {
                    // Older clients predate attached_thread_parent_id.
                    if (side || byId || sqlite3_prepare16_v2(db,"SELECT rollout_path,id FROM threads WHERE "+
                        byName+" LIMIT 2",-1,out stmt,IntPtr.Zero)!=0) return null;
                }
                if (sqlite3_bind_text16(stmt, 1, key, -1, new IntPtr(-1))!=0 || sqlite3_step(stmt)!=100) return null;
                var path=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0));
                var parent=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,1));
                if (sqlite3_step(stmt)!=101) return null;
                if (side)
                {
                    sqlite3_finalize(stmt); stmt=IntPtr.Zero;
                    var child=ActiveChild(home,parent);
                    const string lookup="SELECT rollout_path FROM threads WHERE archived=0 AND "+
                        "attached_thread_parent_id=?1 AND id=?2 LIMIT 2";
                    if (String.IsNullOrEmpty(child) ||
                        sqlite3_prepare16_v2(db,lookup,-1,out stmt,IntPtr.Zero)!=0 ||
                        sqlite3_bind_text16(stmt,1,parent,-1,new IntPtr(-1))!=0 ||
                        sqlite3_bind_text16(stmt,2,child,-1,new IntPtr(-1))!=0 ||
                        sqlite3_step(stmt)!=100) return null;
                    path=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0));
                    if (sqlite3_step(stmt)!=101) return null;
                }
                if (String.IsNullOrEmpty(path)) return null;
                if (path.StartsWith(@"\\?\",StringComparison.Ordinal)) path=path.Substring(4);
                path=Path.GetFullPath(path);
                var sessions=Path.GetFullPath(Path.Combine(home, "sessions")) + Path.DirectorySeparatorChar;
                return path.StartsWith(sessions,StringComparison.OrdinalIgnoreCase) &&
                    path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
            }
            finally
            {
                if (stmt!=IntPtr.Zero) sqlite3_finalize(stmt);
                if (db!=IntPtr.Zero) sqlite3_close(db);
            }
        }

        static object Entry(Map data,string key)
        {
            object v;
            return data!=null && data.TryGetValue(key,out v)?v:null;
        }

        // Query a single per-parent routing record. UIA's tab number is transient; the saved
        // activeTabId and the database's parent relationship must agree before using a child.
        static string ActiveChild(string home,string parent)
        {
            string path=Path.Combine(home,".codex-global-state.sqlite");
            if (String.IsNullOrEmpty(parent) || !File.Exists(path)) return null;
            const string sql="SELECT value FROM settings WHERE scope='atom' AND key=?1 AND length(value)<1048576";
            IntPtr db=IntPtr.Zero, stmt=IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero)!=0 ||
                    sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero)!=0 ||
                    sqlite3_bind_text16(stmt,1,"thread-tab-routes-v1:"+parent,-1,new IntPtr(-1))!=0 ||
                    sqlite3_step(stmt)!=100) return null;
                var json=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0));
                if (String.IsNullOrEmpty(json) || sqlite3_step(stmt)!=101) return null;
                var record=new JavaScriptSerializer().DeserializeObject(json) as Map;
                var topology=Entry(record,"topology") as Map;
                var right=Entry(topology,"right") as Map;
                var tab=Entry(right,"activeTabId") as string;
                var routes=Entry(record,"routes") as object[];
                if (routes==null || String.IsNullOrEmpty(tab) || !Equals(Entry(right,"open"),true) ||
                    Equals(Entry(topology,"tabsHidden"),true)) return null;
                string child=null;
                foreach (var item in routes)
                {
                    var route=item as Map;
                    if (!Equals(Entry(route,"tabId"),tab)) continue;
                    if (child!=null || !Equals(Entry(route,"kind"),"local-side-chat")) return null;
                    var args=Entry(route,"params") as Map;
                    if (!Equals(Entry(args,"attached"),true) || !Equals(Entry(args,"hostId"),"local") ||
                        !Equals(Entry(args,"sourceConversationId"),parent)) return null;
                    child=Entry(args,"conversationId") as string;
                    if (String.IsNullOrEmpty(child) || child==parent) return null;
                }
                return child;
            }
            finally
            {
                if (stmt!=IntPtr.Zero) sqlite3_finalize(stmt);
                if (db!=IntPtr.Zero) sqlite3_close(db);
            }
        }
    }

    // A context window spans turns. Start a fresh breakdown after a compaction.
    internal sealed class WindowStats
    {
        public long? Limit, Used, First, Reasoning=0, Written=0;
        public long? Cached=0, TotalInput=0;
        public int? Misses=0;
        public int Calls;
        public long? Read
        {
            get {
                long? remaining=Used-First-Reasoning-Written;
                return remaining>=0 ? remaining : null;
            }
        }
        public double? CachePercent { get { return TotalInput>0 ? 100.0*Cached/TotalInput : null; } }
        public double? Percent { get { return Limit>0 ? 100.0*Used/Limit : null; } }
        public WindowStats Copy() { return (WindowStats)MemberwiseClone(); }
        public void Add(long? input,long? cached,long output,long? reasoning,long? total)
        {
            if (Calls==0) First=input;
            if (!cached.HasValue || !input.HasValue || cached>input) { Cached=null; Misses=null; }
            // A new context starts cold. Only subsequent calls with no reused input are misses.
            if (Calls>0 && cached==0 && input>0) Misses++;
            Calls++;
            TotalInput+=input; Cached+=cached;
            Used=total ?? (input+output);
            if (reasoning>output) reasoning=null;
            Reasoning+=reasoning; Written+=output-reasoning;
        }
    }

    internal class Reading
    {
        public WindowStats Window=new WindowStats();
        public List<long> Ttft=new List<long>();
        public double? Speed;
        public double? StreamSpeed,StreamSeconds,FirstOutputSeconds;
        public long? StreamTokens;
        public int StreamParts;
        public string StreamState="waiting";
        public long? TurnOutput, TurnInput, Reasoning, Cached;
        public long LastOutput;
        public double Seconds;
        public DateTime? Measured;
        public bool Done;
        public List<double> History = new List<double>();
        public string Source;
        public Reading Copy()
        {
            var r=(Reading)MemberwiseClone();
            r.History=new List<double>(History);
            r.Window=Window.Copy(); r.Ttft=new List<long>(Ttft);
            return r;
        }
        public object Report()
        {
            return new {
                state=Measured.HasValue ? (Done ? "completed" : "sampled") : "waiting_for_usage",
                as_of_utc=Measured.HasValue ? Measured.Value.ToString("o") : null,
                latest_avg_output_tok_s=Speed.HasValue?(double?)Math.Round(Speed.Value,2):null,
                estimated_stream_tok_s=StreamSpeed.HasValue?(double?)Math.Round(StreamSpeed.Value,2):null,
                stream_state=StreamState,
                stream_output_tokens=StreamTokens,
                stream_intervals_tokens=StreamTokens-StreamParts,
                stream_seconds=StreamSeconds.HasValue?(double?)Math.Round(StreamSeconds.Value,3):null,
                estimated_first_output_ms=FirstOutputSeconds.HasValue?(double?)Math.Round(FirstOutputSeconds.Value*1000):null,
                displayed_rate=StreamSpeed.HasValue?"stream_estimate":Speed.HasValue?"effective":"unavailable",
                latest_seconds=Seconds>0?(double?)Math.Round(Seconds,3):null,
                latest_output=Measured.HasValue?(long?)LastOutput:null,
                turn_output=TurnOutput, turn_input=TurnInput, turn_cached_input=Cached,
                turn_reasoning_output=Reasoning, basis=Source,
                context_tokens=Window.Used, context_limit=Window.Limit,
                context_percent=Window.Percent, window_cache_percent=Window.CachePercent,
                zero_cache_followups=Window.Calls>0 ? Window.Misses : null,
                window_requests=Window.Calls,
                estimated_context_split=Window.Read.HasValue ? new {
                    initial_input=Window.First, additional_input=Window.Read,
                    reasoning_output=Window.Reasoning, other_output=Window.Written } : null,
                completed_turn_ttft_ms=Ttft.Count==0 ? null :
                    new { min=Ttft.Min(), max=Ttft.Max(), recent_turns=Ttft.Count }
            };
        }
    }

    // Keep only a bounded prefix of each line. Long image/message/tool payloads never enter the JSON parser.
    internal sealed class UsageReader
    {
        const int Prefix=16384, Footer=640;
        readonly byte[] line=new byte[Prefix], block=new byte[65536], footer=new byte[Footer];
        int used, tail;
        bool hasRecord, completeTurn, skipOpaque;
        string path, turnId, previousResponse;
        long offset, oldTotal=-1;
        DateTime? start;
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        readonly List<OutputPart> parts=new List<OutputPart>();
        StreamTiming timing;
        public Reading Value=new Reading();

        public Reading Update(string file)
        {
            using (var f=new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite|FileShare.Delete,65536))
            {
                long length=f.Length;
                if (path!=file || length<offset)
                {
                    path=file; used=0; tail=0; offset=0; skipOpaque=false; Value=new Reading();
                    hasRecord=false; oldTotal=-1; Reset(null,null);
                }
                f.Position=offset;
                while (offset<length)
                {
                    int n=f.Read(block,0,(int)Math.Min(block.Length,length-offset));
                    if (n==0) break;
                    int i=0;
                    while (i<n)
                    {
                        int end=Array.IndexOf(block,(byte)10,i,n-i);
                        int count=(end<0 ? n : end)-i;
                        AppendHeader(i,count);
                        if (used==Prefix && count>0)
                        {
                            int take=Math.Min(count,Footer);
                            int keep=Math.Min(Footer-take,tail);
                            if (keep!=0) Buffer.BlockCopy(footer,tail-keep,footer,0,keep);
                            Buffer.BlockCopy(block,i+count-take,footer,keep,take);
                            tail=keep+take;
                        }
                        if (end<0) break;
                        if (used>0)
                        {
                            string header=Encoding.UTF8.GetString(line,0,Math.Min(used,190));
                            if (header.Contains("\"response_item\"") && (header.Contains("\"message\"") ||
                                header.Contains("\"function_call\"") || header.Contains("\"custom_tool_call\"")))
                                Parse(Encoding.UTF8.GetString(line,0,Math.Min(used,4096)));
                            else if (header.Contains("\"task_complete\"") && used==Prefix)
                                Parse(header+Encoding.UTF8.GetString(footer,0,tail));
                            else if (used>190 && used<Prefix &&
                                (header.Contains("\"token_usage_record\"") || header.Contains("\"token_count\"") ||
                                header.Contains("\"task_started\"") || header.Contains("\"task_complete\"")))
                                Parse(Encoding.UTF8.GetString(line,0,used));
                            else Parse(header);
                        }
                        used=0; tail=0; skipOpaque=false; i=end+1;
                    }
                    offset+=n;
                }
            }
            // Resolve only the latest completed sample, even on a cold scan of a long session.
            if (timing!=null) timing.Resolve(Value);
            return Value;
        }

        void AppendHeader(int offsetInBlock,int count)
        {
            // Some response items put the opaque base64 field before id. Skip that field
            // across read boundaries, keeping the header and metadata after its closing quote.
            if (!skipOpaque && used<256)
            {
                int take=Math.Min(256-used,count);
                Buffer.BlockCopy(block,offsetInBlock,line,used,take);
                used+=take; offsetInBlock+=take; count-=take;
                if (used==256)
                {
                    string head=Encoding.ASCII.GetString(line,0,256);
                    const string field=",\"encrypted_content\":\"";
                    int pos=head.IndexOf(field,StringComparison.Ordinal);
                    if (pos>=0 && head.Contains("\"type\":\"response_item\"") &&
                        head.IndexOf('"',pos+field.Length)<0)
                    {
                        used=pos; skipOpaque=true;
                    }
                }
            }
            if (skipOpaque)
            {
                int end=Array.IndexOf(block,(byte)'"',offsetInBlock,count);
                if (end<0) return;
                count-=end+1-offsetInBlock;
                offsetInBlock=end+1; skipOpaque=false;
            }
            int bytes=Math.Min(Prefix-used,count);
            if (bytes>0) { Buffer.BlockCopy(block,offsetInBlock,line,used,bytes); used+=bytes; }
        }

        void Reset(string id, DateTime? when)
        {
            Value=new Reading {Window=Value.Window, Ttft=Value.Ttft};
            parts.Clear(); timing=null;
            previousResponse=null; turnId=id; start=when; completeTurn=when.HasValue;
        }

        static Map Obj(Map m,string key)
        {
            object value;
            return m!=null && m.TryGetValue(key,out value) ? value as Map : null;
        }
        static string Str(Map m,string key)
        {
            object value;
            return m!=null && m.TryGetValue(key,out value) ? value as string : null;
        }
        static long? Count(Map m,string key)
        {
            object v;
            if (m==null || !m.TryGetValue(key,out v) || !(v is int || v is long)) return null;
            var x=Convert.ToInt64(v);
            return x<0 ? null : (long?)x;
        }
        void Sample(DateTime at, long output, string kind, Map usage,Map record=null)
        {
            var v=Value;
            v.Window.Add(Count(usage,"input_tokens"),Count(usage,"cached_input_tokens"),output,
                Count(usage,"reasoning_output_tokens"),Count(usage,"total_tokens"));
            v.Speed=null; v.Seconds=0; v.LastOutput=output; v.Measured=at; v.Source=kind;
            timing=null;
            v.StreamSpeed=null; v.StreamSeconds=null; v.FirstOutputSeconds=null; v.StreamTokens=null; v.StreamParts=0;
            v.StreamState=record==null?"legacy":"missing_timing";
            if (start.HasValue && at>start.Value)
            {
                double seconds=(at-start.Value).TotalSeconds;
                if (seconds>=0.1 && output>0)
                {
                    v.Seconds=seconds; v.Speed=output/seconds;
                    var reasoning=Count(usage,"reasoning_output_tokens");
                    string thread=Str(record,"thread_id"),turn=Str(record,"turn_id");
                    if (!String.IsNullOrEmpty(thread) && !String.IsNullOrEmpty(turn) &&
                        parts.Count>0 && parts.Count<=64 && reasoning.HasValue && output-reasoning.Value>=parts.Count)
                        timing=new StreamTiming(thread,turn,start.Value,at,output-reasoning.Value,parts);
                }
            }
            parts.Clear();
            start=at;
        }

        internal void Parse(string s)
        {
            // Match only outer event headers. A quoted example inside a message is never a usage event.
            int p=s.IndexOf("\"timestamp\":\"",StringComparison.Ordinal);
            if (p<0 || p>8) return;
            int end=s.IndexOf('"',p+13);
            if (end<0) return;
            int first=s.IndexOf(",\"type\":\"",end+1,Math.Min(80,s.Length-end-1),StringComparison.Ordinal);
            if (first<0) return;
            string tag=s.Substring(first,Math.Min(105,s.Length-first));
            if (tag.StartsWith(",\"type\":\"compacted\",",StringComparison.Ordinal) ||
                tag.StartsWith(",\"type\":\"event_msg\",\"payload\":{\"type\":\"context_compacted\"",StringComparison.Ordinal))
            {
                Value.Window=new WindowStats {Limit=Value.Window.Limit}; start=null; parts.Clear(); return;
            }
            bool record=tag.StartsWith(",\"type\":\"token_usage_record\",",StringComparison.Ordinal);
            bool ev=tag.StartsWith(",\"type\":\"event_msg\",\"payload\":{\"type\":\"",StringComparison.Ordinal);
            const string itemPrefix=",\"type\":\"response_item\",\"payload\":{\"type\":\"";
            bool item=tag.StartsWith(itemPrefix,StringComparison.Ordinal);
            bool tool=item
                && (tag.Contains("\"function_call_output\"") || tag.Contains("\"custom_tool_call_output\"") || tag.Contains("\"tool_search_output\""));
            if (!record && !ev && !item) return;
            DateTime at;
            if (!DateTime.TryParse(s.Substring(p+13,end-p-13),CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal,out at)) return;
            if (tool)
            {
                // Legacy token_count is emitted *after* the tool. It cannot use this as its start.
                if (hasRecord && !Value.Done && (!start.HasValue || at>start)) start=at;
                return;
            }
            if (item)
            {
                int closing=tag.IndexOf('"',itemPrefix.Length);
                if (closing<0) return;
                string type=tag.Substring(itemPrefix.Length,closing-itemPrefix.Length);
                if (type=="message" || type=="custom_tool_call" || type=="function_call")
                {
                    var part=OutputPart.Parse(s,type,at);
                    if (part!=null && parts.Count<65) parts.Add(part);
                }
                return;
            }
            if (ev && (tag.Contains("\"task_complete\"") || tag.Contains("\"turn_aborted\"")))
            {
                // TTFT sits after last_agent_message, which can be very long. Never parse the message.
                const string key=",\"time_to_first_token_ms\":";
                int pos=s.LastIndexOf(key,StringComparison.Ordinal);
                if (!Value.Done && pos>=0 && tag.Contains("\"task_complete\""))
                {
                    pos+=key.Length; int stop=pos;
                    while (stop<s.Length && s[stop]>='0' && s[stop]<='9') stop++;
                    long ms;
                    if (long.TryParse(s.Substring(pos,stop-pos),out ms) && ms>=0)
                    {
                        Value.Ttft.Add(ms);
                        if (Value.Ttft.Count>20) Value.Ttft.RemoveAt(0);
                    }
                }
                Value.Done=true; start=null; return;
            }
            if (!record && !tag.Contains("\"task_started\"") && !tag.Contains("\"token_count\"")) return;
            if (s.Length>=Prefix) return;
            Map data;
            try { data=Obj(json.Deserialize<Map>(s),"payload"); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            if (data==null) return;
            if (ev && Str(data,"type")=="task_started")
            {
                Reset(Str(data,"turn_id"),at);
                Value.Window.Limit=Count(data,"model_context_window")??Value.Window.Limit;
                return;
            }
            if (record)
            {
                var id=Str(data,"turn_id");
                var response=Str(data,"response_id");
                if (turnId!=null && id!=null && id!=turnId) Reset(id,null);
                if (response!=null && response==previousResponse) { parts.Clear(); return; }
                var usage=Obj(data,"usage"); var turn=Obj(data,"turn_token_usage");
                var amount=Count(usage,"output_tokens");
                if (!amount.HasValue) return;
                hasRecord=true; previousResponse=response; turnId=id;
                Value.TurnOutput=Count(turn,"output_tokens"); Value.TurnInput=Count(turn,"input_tokens");
                Value.Cached=Count(turn,"cached_input_tokens"); Value.Reasoning=Count(turn,"reasoning_output_tokens");
                Sample(at,amount.Value,"response",usage,data);
                return;
            }
            if (!ev || Str(data,"type")!="token_count") return;
            Map info=Obj(data,"info"), last=Obj(info,"last_token_usage");
            Value.Window.Limit=Count(info,"model_context_window")??Value.Window.Limit;
            if (hasRecord) return;
            var total=Count(Obj(info,"total_token_usage"),"output_tokens");
            var output=Count(last,"output_tokens");
            if (!total.HasValue || !output.HasValue || total==oldTotal || Value.Done) return;
            oldTotal=total.Value;
            if (completeTurn)
            {
                Value.TurnOutput=(Value.TurnOutput??0)+output;
                Value.TurnInput=(Value.TurnInput??0)+Count(last,"input_tokens");
                Value.Cached=(Value.Cached??0)+Count(last,"cached_input_tokens");
                Value.Reasoning=(Value.Reasoning??0)+Count(last,"reasoning_output_tokens");
            }
            Sample(at,output.Value,"legacy_event_interval",last);
        }
    }
}

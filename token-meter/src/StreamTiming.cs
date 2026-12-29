using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TokenMeter
{
    internal sealed class OutputPart
    {
        public string Id, Kind;
        public DateTime End;

        // The header has no need for message content or call arguments. Only look for the
        // serialized top-level ID and role, never for an event embedded in a quoted string.
        static string Field(string header,string key)
        {
            string marker=",\""+key+"\":\"";
            int i=header.IndexOf(marker,StringComparison.Ordinal);
            if (i<0) return null;
            i+=marker.Length;
            int end=header.IndexOf('"',i);
            return end<=i || end-i>180 ? null : header.Substring(i,end-i);
        }
        public static OutputPart Parse(string header,string kind,DateTime end)
        {
            if (kind=="message" && Field(header,"role")!="assistant") return null;
            return new OutputPart {Id=Field(header,"id"),Kind=kind,End=end};
        }
    }

    internal sealed class StreamTiming
    {
        public readonly string Thread,Turn;
        public readonly DateTime Start,End;
        public readonly OutputPart[] Parts;
        public readonly long Tokens;
        int attempts;
        DateTime next;
        public StreamTiming(string thread,string turn,DateTime start,DateTime end,long tokens,List<OutputPart> items)
        {
            Thread=thread; Turn=turn; Start=start; End=end; Tokens=tokens; Parts=items.ToArray();
        }
        public void Resolve(Reading reading)
        {
            const int limit=8;
            if (attempts>=limit || DateTime.UtcNow<next) return;
            ++attempts;
            next=DateTime.UtcNow.AddMilliseconds(350*attempts);
            // The diagnostic DB can commit a few seconds after the rollout. Retrying never
            // starts another model request and only rechecks this same, bounded time interval.
            reading.StreamState=attempts<limit && (DateTime.UtcNow-End).TotalSeconds<12 ? "pending_timing":"missing_timing";
            if (reading.StreamState=="missing_timing") attempts=limit;
            var starts=Sessions.ItemStarts(this);
            if (starts==null) return;
            DateTime previous=Start;
            double seconds=0;
            double? first=null;
            foreach (var part in Parts)
            {
                DateTime begin;
                if (String.IsNullOrEmpty(part.Id) || !starts.TryGetValue(part.Kind+"/"+part.Id,out begin)) return;
                // Rollout timestamps are ms resolution. A part must belong to this request and
                // start before it finished. Reject duplicate matches, overlaps and reordered items.
                if (begin<previous.AddMilliseconds(-3) || begin>part.End || part.End>End) return;
                if (!first.HasValue) first=(begin-Start).TotalSeconds;
                seconds+=(part.End-begin).TotalSeconds;
                previous=part.End;
            }
            if (!first.HasValue || first.Value<0 || seconds<=0) return;
            attempts=limit;
            reading.FirstOutputSeconds=first;
            reading.StreamSeconds=seconds;
            reading.StreamTokens=Tokens;
            reading.StreamParts=Parts.Length;
            // Very short calls arrive in bursts. Do not present a spurious high rate.
            if (seconds<1.0 || Tokens<20) { reading.StreamState="short_sample"; return; }
            // The first delivery per part is approximated by one token. This is the observed
            // client output interval, not GPU throughput or an exact token-by-token clock.
            reading.StreamSpeed=(Tokens-Parts.Length)/seconds;
            reading.StreamState="estimated";
            reading.History.Add(reading.StreamSpeed.Value);
            if (reading.History.Count>14) reading.History.RemoveAt(0);
        }
    }

    internal static partial class Sessions
    {
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr stmt,int col);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_int64(IntPtr stmt,int index,long value);
        static readonly DateTime Epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        static string Home()
        {
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            return String.IsNullOrWhiteSpace(home)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"):home;
        }

        // Query only public item metadata for the exact local thread/turn/time interval.
        // Exclude the second 'Output item' emitted by the completion handler.
        internal static Dictionary<string,DateTime> ItemStarts(StreamTiming sample)
        {
            const string sql=@"SELECT ts, ts_nanos,
                substr(feedback_log_body,instr(feedback_log_body,'Output item item_type='),320)
                FROM logs WHERE thread_id=?1 AND ts BETWEEN ?2 AND ?3
                AND target='codex_core::stream_events_utils'
                AND instr(feedback_log_body,?4)>0
                AND instr(feedback_log_body,'Output item item_type=')>0
                AND instr(feedback_log_body,'output_item_done')=0 LIMIT 129";
            string path=Path.Combine(Home(),"logs_2.sqlite");
            if (!File.Exists(path)) return null;
            var result=new Dictionary<string,DateTime>(StringComparer.Ordinal);
            IntPtr db=IntPtr.Zero,stmt=IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero)!=0 ||
                    sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero)!=0 ||
                    sqlite3_bind_text16(stmt,1,sample.Thread,-1,new IntPtr(-1))!=0 ||
                    sqlite3_bind_int64(stmt,2,(long)(sample.Start-Epoch).TotalSeconds)!=0 ||
                    sqlite3_bind_int64(stmt,3,(long)(sample.End-Epoch).TotalSeconds)!=0 ||
                    sqlite3_bind_text16(stmt,4,"try_run_sampling_request{turn_id="+sample.Turn+" ",-1,new IntPtr(-1))!=0)
                    return null;
                int rc,rows=0;
                while ((rc=sqlite3_step(stmt))==100)
                {
                    if (++rows>128) return null;
                    long ts=sqlite3_column_int64(stmt,0),ns=sqlite3_column_int64(stmt,1);
                    if (ns<0 || ns>=1000000000) return null;
                    var at=Epoch.AddTicks(ts*TimeSpan.TicksPerSecond+ns/100);
                    if (at<sample.Start || at>sample.End) continue;
                    var tail=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,2));
                    if (tail==null) continue;
                    string[] fields=tail.Split('"');
                    if (fields.Length<5 || fields[0]!="Output item item_type=" || fields[2]!=" item_id=") continue;
                    if (fields[1]=="reasoning") continue;
                    string key=fields[1]+"/"+fields[3];
                    if (result.ContainsKey(key)) return null;
                    result.Add(key,at);
                }
                return rc==101 && result.Count==sample.Parts.Length ? result : null;
            }
            finally
            {
                if (stmt!=IntPtr.Zero) sqlite3_finalize(stmt);
                if (db!=IntPtr.Zero) sqlite3_close(db);
            }
        }
    }
}

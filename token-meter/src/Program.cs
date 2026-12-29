using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TokenMeter
{
    internal static class Settings
    {
        const string Signal=@"Local\Flabur.TokenMeter.Overlay.v1";
        static readonly string Dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexTokenMeter");
        static bool Has(string flag) { return File.Exists(Path.Combine(Dir,flag)); }
        static void Set(string flag,bool enabled)
        {
            string p=Path.Combine(Dir,flag);
            if (enabled) { Directory.CreateDirectory(Dir); File.WriteAllText(p,"1"); }
            else if (File.Exists(p)) File.Delete(p);
        }
        public static bool Enabled { get { return Has("enabled"); } set { Set("enabled",value); } }
        public static bool SpeedOnly { get { return Has("speed-only"); } set { Set("speed-only",value); } }
        public static bool Running
        {
            get {
                EventWaitHandle handle;
                if (!EventWaitHandle.TryOpenExisting(Signal,out handle)) return false;
                using(handle) return !handle.WaitOne(0);
            }
        }
        public static void Start()
        {
            if (Running || !Enabled || Composer.AnyWindow()==IntPtr.Zero) return;
            var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--overlay")
                {UseShellExecute=true, WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory};
            using (var p=Process.Start(info)) { }
        }
        public static object Toggle(bool visible)
        {
            Enabled=visible;
            if (visible) { Start(); SpinWait.SpinUntil(()=>Running,1800); }
            else
            {
                EventWaitHandle handle;
                if (EventWaitHandle.TryOpenExisting(Signal,out handle)) using (handle) handle.Set();
            }
            return new { enabled=Enabled, running=Running };
        }
        public static void Run()
        {
            bool created;
            using (var stop=new EventWaitHandle(false,EventResetMode.ManualReset,Signal,out created))
            {
                if (!created || !Enabled) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var context=new MeterContext(stop)) Application.Run(context);
            }
        }
    }

    internal static class Program
    {
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        static object Probe(bool debug)
        {
            var reader=new Composer();
            var slot=debug ? reader.Probe() : reader.Poll(Composer.GetForegroundWindow());
            var side=reader.Side;
            return new {enabled=Settings.Enabled,running=Settings.Running, state=reader.State,
                foreground=slot!=null && slot.Window==Composer.GetForegroundWindow(),
                bounds=(!debug || slot==null) ? null : Artwork.Hit(slot,Settings.SpeedOnly).ToString(),
                reading=(slot==null || slot.Stats==null) ? null : slot.Stats.Report(),
                side_chat=side==null ? null : new {state=reader.SideState,
                    bounds=debug?Artwork.Hit(side,Settings.SpeedOnly).ToString():null,
                    reading=side.Stats==null?null:side.Stats.Report()} };
        }
        static object Current()
        {
            var f=Sessions.Find(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"),true);
            return new { enabled=Settings.Enabled, running=Settings.Running,
                reading=f==null ? null:new UsageReader().Update(f).Report() };
        }
        static readonly object[] Tools={
            new {
                name="get_meter_stats", title="Read Token Meter",
                description="Read the foreground Windows Codex chat's estimated stream rate, effective output tok/s, TTFT, turn and context usage. An open side chat is returned separately under side_chat. No chat text.",
                inputSchema=new { type="object",properties=new {}, additionalProperties=false },
                annotations=new { readOnlyHint=true,openWorldHint=false }
            },
            new {
                name="set_meter_visible", title="Show or hide Token Meter",
                description="Enable or disable the local, click-through Windows token readout next to the Codex model picker. Remembers the choice for the next plugin start.",
                inputSchema=new {type="object",properties=new { visible=new {type="boolean"} }, required=new[]{"visible"},additionalProperties=false },
                annotations=new {readOnlyHint=false,destructiveHint=false,idempotentHint=true,openWorldHint=false}
            }
        };
        static object Get(Map m,string key)
        {
            object v;
            return m!=null && m.TryGetValue(key,out v)?v:null;
        }
        static void Reply(object id,object value)
        { Console.WriteLine(Json.Serialize(new { jsonrpc="2.0",id=id,result=value })); }
        static void Error(object id,int code,string message)
        { Console.WriteLine(Json.Serialize(new { jsonrpc="2.0",id=id,error=new {code=code,message=message} })); }
        static void Server()
        {
            bool initialized=false;
            string line;
            while ((line=Console.ReadLine())!=null)
            {
                object id=null;
                try
                {
                    var msg=Json.Deserialize<Map>(line);
                    id=Get(msg,"id");
                    string method=Get(msg,"method") as string;
                    var args=Get(msg,"params") as Map;
                    if (method=="notifications/initialized")
                    {
                        if (initialized && Settings.Enabled) Settings.Start();
                        continue;
                    }
                    if (id==null) continue;
                    switch (method)
                    {
                        case "initialize":
                            string version=Get(args,"protocolVersion") as string;
                            if (version!="2024-11-05" && version!="2025-03-26" && version!="2025-06-18") version="2025-11-25";
                            initialized=true;
                            Reply(id,new {protocolVersion=version, capabilities=new {tools=new{}},
                                serverInfo=new {name="token-meter",version="1.3.1"}});
                            break;
                        case "ping": Reply(id,new {}); break;
                        case "tools/list": Reply(id,new {tools=Tools}); break;
                        case "tools/call":
                            if (!initialized) { Error(id,-32600,"Initialize first"); break; }
                            string name=Get(args,"name") as string;
                            var values=Get(args,"arguments") as Map;
                            object result;
                            if (name=="get_meter_stats") result=Probe(false);
                            else if (name=="set_meter_visible" && Get(values,"visible") is bool)
                                result=Settings.Toggle((bool)values["visible"]);
                            else { Error(id,-32602,"Unknown tool or missing visible boolean"); break; }
                            Reply(id,new { content=new[]{new {type="text",text=Json.Serialize(result)}},structuredContent=result });
                            break;
                        default: Error(id,-32601,"Method not found"); break;
                    }
                }
                catch (ArgumentException) { Error(id,-32700,"Invalid message"); }
                catch (Exception) { if (id!=null) Error(id,-32603,"Local meter unavailable"); }
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            Composer.SetProcessDpiAwarenessContext(new IntPtr(-4));
            string action=args.Length==0?"--show":args[0];
            try
            {
                if (action=="--overlay") { Settings.Run(); return 0; }
                var encoding=new UTF8Encoding(false);
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),encoding){AutoFlush=true});
                if (action=="--mcp")
                {
                    Console.SetIn(new StreamReader(Console.OpenStandardInput(),encoding));
                    Server(); return 0;
                }
                object data;
                switch (action)
                {
                    case "--probe": data=Probe(true); break;
                    case "--status": data=Current(); break;
                    case "--show": data=Settings.Toggle(true); break;
                    case "--hide": data=Settings.Toggle(false); break;
                    default: return 2;
                }
                Console.WriteLine(Json.Serialize(data));
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine("Token Meter: "+e.GetType().Name); return 1; }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using System.Runtime.InteropServices;
using D=System.Collections.Generic.Dictionary<string,object>;
using Shape=System.Windows.Shapes;

class Pop {
 // HarnessPop keeps the legacy IPC names, preferences and Run key for upgrades.
 static string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
 static string stopName=@"Local\CodexPop_Stop_v1";
 static string demoName=@"Local\CodexPop_Demo_v1";
 static string statePath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"AppData","Local","CodexPop","state.txt");
 static JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=int.MaxValue};
 static Dictionary<string,string> names=new Dictionary<string,string>();
 static List<string[]> cards=new List<string[]>();
 static Window win;
 static int page;
 static double tick;
 static DispatcherTimer demoTimer;
 static bool demoRunning;
 static RotateTransform bgRotator;
 static List<OrbitMascot> orbiters=new List<OrbitMascot>();
 static DateTime animStart=DateTime.UtcNow;
 static string Val(D d,string k){return d!=null&&d.ContainsKey(k)?Convert.ToString(d[k]):"";}
 static D Child(D d,string k){return d!=null&&d.ContainsKey(k)?d[k] as D:null;}
 static D Parse(string s){try{return json.Deserialize<D>(s);}catch{return null;}}
 static FileStream Open(string f){return File.Open(f,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}

 static readonly string quotaDir=Path.GetDirectoryName(statePath);
 static readonly string quotaInbox=Path.Combine(quotaDir,"quota-confirmed.txt");
 static readonly string quotaSeen=Path.Combine(quotaDir,"quota-seen.txt");
 static long pendingQuotaReset=0;
 static DateTime quotaScanAt=DateTime.MinValue;
 static long UnixNow(){return (long)(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;}
 static bool SameQuota(long a,long b){return a>0&&b>0&&Math.Abs(a-b)<=60;}
 static long SeenQuota(){try{long n;return long.TryParse(File.ReadAllText(quotaSeen).Trim(),out n)?n:0;}catch{return 0;}}
 static bool IsQuota(string[] row){return row.Length>=5&&row[3]=="quota";}
 static void PushQuota(long reset,int remaining,bool confirmed){
  if(demoRunning)return;
  string title=confirmed?"五小时额度已刷新":"五小时额度刷新时间已到";
  string body=confirmed?"剩余额度 "+remaining+"%":"预计已刷新，请以账号实际额度为准";
  string id=reset.ToString(CultureInfo.InvariantCulture);
  if(SameQuota(SeenQuota(),reset)||SameQuota(quotaHandled,reset)){
   if(confirmed){
    var existing=cards.FirstOrDefault(x=>IsQuota(x)&&SameQuota(long.Parse(x[4]),reset));
    if(existing!=null&&existing[1]!=title){existing[1]=title;existing[2]=body;if(win!=null&&win.IsVisible)Show();}
   }
   return;
  }
  quotaHandled=reset;
  try{Directory.CreateDirectory(quotaDir);File.WriteAllText(quotaSeen,id);}catch{}
  cards.Insert(0,new[]{"gpt",title,body,"quota",id});page=0;Show();
 }
 static void QueueQuota(long reset,int remaining,bool confirmed){Application.Current.Dispatcher.BeginInvoke(new Action(()=>PushQuota(reset,remaining,confirmed)));}
 static int ConfirmQuota(string[] args){
  long reset;int remaining;
  if(args.Length!=3||!long.TryParse(args[1],out reset)||!int.TryParse(args[2],out remaining)||remaining<1||remaining>100||reset<UnixNow()-86400||reset>UnixNow()+120)return 3;
  if(!Enabled())return 2;
  try{
   Directory.CreateDirectory(quotaDir);
   string t=quotaInbox+"."+Guid.NewGuid().ToString("N")+".tmp";
   File.WriteAllText(t,reset.ToString(CultureInfo.InvariantCulture)+" "+remaining.ToString(CultureInfo.InvariantCulture));
   if(File.Exists(quotaInbox))File.Replace(t,quotaInbox,null);else File.Move(t,quotaInbox);
   return 0;
  }catch{return 9;}
 }
 class QuotaSample {public long At,Reset;public double Used;}
 static QuotaSample ReadQuotaLine(string line){
  if(!line.Contains("\"rate_limits\""))return null;
  var d=Parse(line);if(d==null||!d.ContainsKey("payload"))return null;
  var payload=d["payload"] as D;if(payload==null||!payload.ContainsKey("rate_limits"))return null;
  var limits=payload["rate_limits"] as D;
  if(Val(limits,"limit_id")!="codex"||!limits.ContainsKey("primary"))return null;
  var pri=limits["primary"] as D;
  if(IntVal(pri,"window_minutes")!=300||!pri.ContainsKey("used_percent")||pri["used_percent"]==null)return null;
  double used;long reset;DateTimeOffset at;
  if(!double.TryParse(Val(pri,"used_percent"),NumberStyles.Float,CultureInfo.InvariantCulture,out used)
    && !double.TryParse(Val(pri,"used_percent"),out used))return null;
  if(used<0||used>100||!long.TryParse(Val(pri,"resets_at"),out reset)||!DateTimeOffset.TryParse(Val(d,"timestamp"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out at))return null;
  long stamp=(long)(at.UtcDateTime-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
  if(reset<stamp-120||reset>stamp+20000)return null;
  return new QuotaSample{At=stamp,Reset=reset,Used=used};
 }
 static QuotaSample LatestQuota(){
  QuotaSample latest=null;string dir=Path.Combine(home,"sessions");
  if(!Directory.Exists(dir))return null;
  var recent=Directory.EnumerateFiles(dir,"rollout-*.jsonl",SearchOption.AllDirectories).Select(f=>new FileInfo(f)).Where(f=>f.LastWriteTimeUtc>DateTime.UtcNow.AddHours(-8)).OrderByDescending(f=>f.LastWriteTimeUtc).Take(20);
  foreach(var f in recent){try{
   using(var fs=Open(f.FullName)){
    long start=Math.Max(0,fs.Length-524288);fs.Position=start;
    using(var r=new StreamReader(fs,Encoding.UTF8,true)){
     if(start>0)r.ReadLine();
     string line;while((line=r.ReadLine())!=null){
      var s=ReadQuotaLine(line);if(s!=null&&(latest==null||s.At>latest.At))latest=s;
     }
    }
   }
  }catch(IOException){}catch(UnauthorizedAccessException){}}
  return latest;
 }
 static void ScanQuota(){
  if(demoRunning)return;
  if((DateTime.UtcNow-quotaScanAt).TotalSeconds<30)return;quotaScanAt=DateTime.UtcNow;
  QuotaSample s=LatestQuota();long now=UnixNow();
  if(s!=null&&s.At>now-21600){
   if(pendingQuotaReset>0&&s.At>=pendingQuotaReset-5&&s.Reset>pendingQuotaReset+60&&s.Used<99.5){
    QueueQuota(pendingQuotaReset,Math.Max(1,(int)Math.Round(100-s.Used)),true);pendingQuotaReset=0;
   }
   if(s.Used>=99.5&&s.Reset>=now-1800)pendingQuotaReset=s.Reset;
  }
  if(pendingQuotaReset>0&&now>=pendingQuotaReset+120&&now<=pendingQuotaReset+1800&&!SameQuota(SeenQuota(),pendingQuotaReset))QueueQuota(pendingQuotaReset,0,false);
 }


 static double Used(D p){double n;return double.TryParse(Val(p,"used_percent"),NumberStyles.Float,CultureInfo.InvariantCulture,out n)?n:-1;}
 static string Exhausted(D limits,D error){
  string s=(Val(limits,"rate_limit_reached_type")+" "+Val(error,"message")).ToLowerInvariant();
  if(s.Contains("weekly")||s.Contains("7-day")||s.Contains("7 day")||s.Contains("seven day")||s.Contains("weekly_limit")||s.Contains("secondary"))return "七日额度已耗尽";
  if(s.Contains("five-hour")||s.Contains("five hour")||s.Contains("5-hour")||s.Contains("5 hour")||s.Contains("primary"))return "五小时额度已耗尽";
  D pri=limits!=null&&limits.ContainsKey("primary")?limits["primary"] as D:null;
  D sec=limits!=null&&limits.ContainsKey("secondary")?limits["secondary"] as D:null;
  bool five=IntVal(pri,"window_minutes")==300&&Used(pri)>=99;
  bool week=IntVal(sec,"window_minutes")==10080&&Used(sec)>=99;
  if(five&&!week)return "五小时额度已耗尽";
  if(week&&!five)return "七日额度已耗尽";
  if(five&&week)return "使用额度耗尽（五小时与七日均接近上限）";
  return "使用额度已耗尽（具体窗口未明）";
 }
 static bool IsInterrupt(string[] row){return row.Length>=4&&row[3]=="interrupt";}
 static string ModelFamily(string model){
  string m=(model??"").ToLowerInvariant();
  if(Regex.IsMatch(m,@"(^|[/:\-_.])(gpt|o[134])([/\-_.:]|$)"))return "gpt";
  if(m.Contains("deepseek"))return "dsh1";
  if(m.Contains("claude"))return "claude";
  if(m.Contains("gemini"))return "gemini";
  if(Regex.IsMatch(m,@"(^|[/:\-_.])glm([/\-_.:]|$)"))return "glm";
  if(m.Contains("kimi")||m.Contains("moonshot"))return "kimi";
  if(m.Contains("qwen"))return "qwen";
  if(m.Contains("grok"))return "grok-witch";
  return "";
 }
 static string CardModel(string[] row){return row.Length>=6?row[5]:"";}
 static string ModelLabel(string family){
  switch(family){case "gpt":return "GPT";case "dsh1":return "DeepSeek";case "claude":return "Claude";case "gemini":return "Gemini";case "glm":return "GLM";case "kimi":return "Kimi";case "qwen":return "Qwen";case "grok-witch":return "Grok";default:return "";}
 }
 static string MascotFamily(string[] row){
  string f=ModelFamily(CardModel(row));if(f!="")return f;
  switch(row[0]){case "dsh":return "dsh1";case "cursor":return "grok-witch";case "antigravity":return "gemini";default:return "gpt";}
 }
 static Dictionary<string,BitmapSource> mascotCache=new Dictionary<string,BitmapSource>();
 static BitmapSource CachedAsset(string name){
  BitmapSource b;if(!mascotCache.TryGetValue(name,out b)){b=LoadAsset(name);mascotCache[name]=b;}return b;
 }
 static BitmapSource MascotFor(string src,string family,Theme th){
  bool error=cards.Any(x=>x[0]==src&&MascotFamily(x)==family&&IsInterrupt(x));
  string suffix=error?"-error.png":".png";
  var b=CachedAsset("pet-model-"+family+suffix);
  if(b!=null)return b;
  if(error){b=CachedAsset("pet-"+src+suffix);if(b!=null)return b;}
  if(family=="gpt"){b=CachedAsset("pet-gpt"+suffix);if(b!=null)return b;}
  if(family=="gemini"){b=CachedAsset("pet-antigravity"+suffix);if(b!=null)return b;}
  if(family=="grok-witch"){b=CachedAsset("pet-cursor"+suffix);if(b!=null)return b;}
  return CachedAsset("pet-model-"+family+".png")??th.Mascot;
 }
 static long quotaHandled=0;
 static string quotaInboxSeen="";
 static void CheckQuotaInbox(){
  if(demoRunning||!File.Exists(quotaInbox))return;
  try{
   string raw=File.ReadAllText(quotaInbox).Trim();
   if(raw==quotaInboxSeen)return;quotaInboxSeen=raw;
   string[] a=raw.Split(' ');long reset;int remaining;
   if(a.Length==2&&long.TryParse(a[0],out reset)&&int.TryParse(a[1],out remaining)&&remaining>0&&remaining<=100&&reset>=UnixNow()-3600&&reset<=UnixNow()+120){
    PushQuota(reset,remaining,true);
   }
   try{File.Delete(quotaInbox);}catch{}
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }

 static long indexSize=-1;
 static void Titles(){
  var path=Path.Combine(home,"session_index.jsonl");
  long size=new FileInfo(path).Length;
  if(size==indexSize)return;
  using(var r=new StreamReader(Open(path))){
   string s;while((s=r.ReadLine())!=null){var d=Parse(s);if(Val(d,"thread_name")!="") names[Val(d,"id")]=Val(d,"thread_name");}
  }
  indexSize=size;
 }
 static string Clean(string s){
  s=Regex.Replace(s,@"(?s)<[^>]*context>.*?</[^>]*context>"," ");
  s=Regex.Replace(s,@"\s+"," ").Trim();
  return Regex.Replace(s,@"^(能不能|可不可以|麻烦你|请你|请)?(帮我|给我|为我)?","").Trim();
 }
 static string Short(string s,int n){
  int[] b=StringInfo.ParseCombiningCharacters(s);
  return b.Length<=n?s:s.Substring(0,b[n-1])+"…";
 }
 class Log {
  public long pos;
  string id="",task="",turn="";
  D quotaLimits;
  bool ignore;
  public void Read(string file,bool initial,Action<string,string> emit){
   if(ignore)return;
   using(var fs=Open(file)){
    long end=fs.Length;if(pos==end)return;
    if(pos==0){
     using(var r=new StreamReader(fs,Encoding.UTF8,true,4096,true)){
      string first=r.ReadLine(); if(first==null)return;
      var m=Parse(first); if(m==null)return;
      var p=m["payload"] as D;
      if(Val(p,"thread_source")!="user" || Val(p,"originator")!="Codex Desktop"){ignore=true;return;}
      id=Val(p,"id");
     }
     fs.Position=0;
    }
    if(initial){pos=end;return;}
    if(end<pos)pos=0;
    fs.Position=pos;
    using(var r=new MemoryStream()){
     byte[] buffer=new byte[65536];
     while(fs.Position<end){
      int n=fs.Read(buffer,0,(int)Math.Min(buffer.Length,end-fs.Position));if(n==0)break;
      int start=0;
      for(int k=0;k<n;k++){
       if(buffer[k]!=10)continue;
       r.Write(buffer,start,k-start);
       pos+=r.Length+1;
       string line=Encoding.UTF8.GetString(r.GetBuffer(),0,(int)r.Length);
       r.SetLength(0);start=k+1;
     
      if(!line.Contains("\"event_msg\""))continue;
      if(line.Contains("\"task_started\"")){quotaLimits=null;}
      if(line.Contains("\"token_count\"")&&line.Contains("\"rate_limits\"")){
       var rateObj=Parse(line);var rp=rateObj!=null&&rateObj.ContainsKey("payload")?rateObj["payload"] as D:null;
       var rl=rp!=null&&rp.ContainsKey("rate_limits")?rp["rate_limits"] as D:null;
       if(Val(rl,"limit_id")=="codex")quotaLimits=rl;
      }
      if(line.Contains("\"UserMessage\"")&&line.Contains("\"item_completed\"")){
       var d=Parse(line);if(d==null)continue;
       var p=d["payload"] as D;if(Val(p,"type")!="item_completed")continue;
       var item=p["item"] as D;if(Val(item,"type")!="UserMessage")continue;
       task=Clean(string.Join(" ",((System.Collections.ArrayList)item["content"]).Cast<object>().Select(x=>Val(x as D,"text"))));
       turn=Val(p,"turn_id");
      }
      if(!line.Contains("\"task_complete\""))continue;
      var obj=Parse(line);if(obj==null)continue;
      var info=obj["payload"] as D;if(Val(info,"type")!="task_complete")continue;
      string tid=Val(info,"turn_id");
      if(turn!=tid||task=="")task=FindTask(file,tid);
      turn=tid;
      string title; if(!names.TryGetValue(id,out title))title="对话 "+Short(id,9);
      if(task==""||Clean(title).StartsWith(Short(task,14).TrimEnd('…'))) {
       string reply=Clean(Val(info,"last_agent_message").Replace("**",""));
       if(reply!="")task=reply;
      }
      var error=info.ContainsKey("error")?info["error"] as D:null;
      if(error!=null){
       string kind=Val(error,"codex_error_info"), message=Val(error,"message").ToLowerInvariant();
       bool quota=kind=="usage_limit_exceeded"||message.Contains("hit your usage limit")||message.Contains("usage limit exceeded");
       emit("GPT 中断 · "+title,quota?Exhausted(quotaLimits,error):"运行异常（非额度类）");
      }else emit("GPT · "+title,task==""?"本轮回答已结束":task);
      }
      r.Write(buffer,start,n-start);
     }
    }
   }
  }
  static string FindTask(string f,string tid){
   using(var r=new StreamReader(Open(f))){
    string s;while((s=r.ReadLine())!=null){
     if(!s.Contains("\"UserMessage\"")||!s.Contains(tid)||!s.Contains("\"item_completed\""))continue;
     var d=Parse(s);if(d==null)continue;
     var p=d["payload"] as D;if(Val(p,"turn_id")!=tid||!p.ContainsKey("item"))continue;
     var i=p["item"] as D;if(Val(i,"type")=="UserMessage")return Clean(string.Join(" ",((System.Collections.ArrayList)i["content"]).Cast<object>().Select(x=>Val(x as D,"text"))));
    }
   }return "";
  }
  }
  static string DshHome(){
   string s=Environment.GetEnvironmentVariable("DSH_HOME");
   return string.IsNullOrEmpty(s)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".dsh"):s;
  }
  static int IntVal(D d,string k){
   int v=0;return d!=null&&d.ContainsKey(k)&&int.TryParse(Convert.ToString(d[k]),out v)?v:0;
  }
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_open_v2(byte[] filename,out IntPtr db,int flags,IntPtr vfs);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_close(IntPtr db);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_busy_timeout(IntPtr db,int ms);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_prepare_v2(IntPtr db,byte[] zSql,int nByte,out IntPtr stmt,IntPtr pzTail);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_bind_text(IntPtr stmt,int idx,byte[] text,int nBytes,IntPtr destructor);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_step(IntPtr stmt);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_finalize(IntPtr stmt);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern IntPtr sqlite3_column_text(IntPtr stmt,int col);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_column_bytes(IntPtr stmt,int col);
  [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern int sqlite3_column_count(IntPtr stmt);
  static byte[] Utf8Z(string s){
   byte[] b=Encoding.UTF8.GetBytes(s==null?"":s);byte[] z=new byte[b.Length+1];Buffer.BlockCopy(b,0,z,0,b.Length);return z;
  }
  static string SqliteText(IntPtr stmt,int col){
   IntPtr p=sqlite3_column_text(stmt,col);if(p==IntPtr.Zero)return "";
   int n=sqlite3_column_bytes(stmt,col);if(n<=0)return "";
   byte[] b=new byte[n];Marshal.Copy(p,b,0,n);return Encoding.UTF8.GetString(b);
  }
  static string[][] SqliteQuery(string path,string sql,params string[] binds){
   return SqliteQueryName(path,1,sql,binds);
  }
  static string[][] SqliteQueryImmutable(string path,string sql,params string[] binds){
   string uri=new Uri(Path.GetFullPath(path)).AbsoluteUri+"?mode=ro&immutable=1";
   return SqliteQueryName(uri,1|0x40,sql,binds);
  }
  static string[][] SqliteQueryName(string name,int flags,string sql,string[] binds){
   IntPtr db=IntPtr.Zero,stmt=IntPtr.Zero;
   try{
    if(sqlite3_open_v2(Utf8Z(name),out db,flags,IntPtr.Zero)!=0)return null;
    sqlite3_busy_timeout(db,400);
    if(sqlite3_prepare_v2(db,Utf8Z(sql),-1,out stmt,IntPtr.Zero)!=0)return null;
    if(binds!=null)for(int i=0;i<binds.Length;i++){
     byte[] b=Utf8Z(binds[i]);
     if(sqlite3_bind_text(stmt,i+1,b,b.Length-1,new IntPtr(-1))!=0)return null;
    }
    var rows=new List<string[]>();
    while(true){
     int rc=sqlite3_step(stmt);
     if(rc==101)break;
     if(rc!=100)return null;
     int n=sqlite3_column_count(stmt);var row=new string[n];
     for(int i=0;i<n;i++)row[i]=SqliteText(stmt,i);
     rows.Add(row);
    }
    return rows.ToArray();
   }catch(Exception){return null;}
   finally{if(stmt!=IntPtr.Zero)sqlite3_finalize(stmt);if(db!=IntPtr.Zero)sqlite3_close(db);}
  }
  static string ContentText(D data,bool images){
   if(data==null||!data.ContainsKey("content"))return "";
   var arr=data["content"] as System.Collections.ArrayList;if(arr==null)return "";
   var parts=new List<string>();bool hasImage=false;
   foreach(var x in arr){
    var c=x as D;if(c==null)continue;
    string t=Val(c,"type");
    if(t=="text"){string text=Val(c,"text");if(text!="")parts.Add(text);}
    else if(t=="image")hasImage=true;
   }
   string joined=Clean(string.Join(" ",parts));
   if(joined==""&&hasImage&&images)joined="[图片]";
   return joined;
  }
  [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern UIntPtr ZSTD_findFrameCompressedSize(IntPtr src,UIntPtr srcSize);
  [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern ulong ZSTD_decompressBound(IntPtr src,UIntPtr srcSize);
  [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern UIntPtr ZSTD_decompress(IntPtr dst,UIntPtr dstCapacity,IntPtr src,UIntPtr compressedSize);
  [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern UIntPtr ZSTD_compressBound(UIntPtr srcSize);
  [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern UIntPtr ZSTD_compress(IntPtr dst,UIntPtr dstCapacity,IntPtr src,UIntPtr srcSize,int level);
  [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
  static extern uint ZSTD_isError(UIntPtr code);
  const uint ZstdMagic=0xFD2FB528;
  static int FrameSize(byte[] b,int off,int len){
   if(len<4)return 0;
   uint m=(uint)(b[off]|(b[off+1]<<8)|(b[off+2]<<16)|(b[off+3]<<24));
   if(m!=ZstdMagic)return -1;
   var h=GCHandle.Alloc(b,GCHandleType.Pinned);
   try{
    UIntPtr sz=ZSTD_findFrameCompressedSize(Marshal.UnsafeAddrOfPinnedArrayElement(b,off),(UIntPtr)len);
    if(ZSTD_isError(sz)!=0)return 0;
    ulong n=sz.ToUInt64();
    return n>int.MaxValue?-1:(int)n;
   }finally{h.Free();}
  }
  static byte[] DecodeFrame(byte[] b,int off,int len){
   var hs=GCHandle.Alloc(b,GCHandleType.Pinned);
   try{
    IntPtr src=Marshal.UnsafeAddrOfPinnedArrayElement(b,off);
    ulong bound=ZSTD_decompressBound(src,(UIntPtr)len);
    if(bound==0||bound==ulong.MaxValue||bound>int.MaxValue)return null;
    byte[] dst=new byte[(int)bound];
    var hd=GCHandle.Alloc(dst,GCHandleType.Pinned);
    try{
     UIntPtr got=ZSTD_decompress(hd.AddrOfPinnedObject(),(UIntPtr)dst.Length,src,(UIntPtr)len);
     if(ZSTD_isError(got)!=0)return null;
     int n=(int)got.ToUInt64();
     if(n!=dst.Length){byte[] exact=new byte[n];Buffer.BlockCopy(dst,0,exact,0,n);return exact;}
     return dst;
    }finally{hd.Free();}
   }finally{hs.Free();}
  }
  static byte[] CompressFrame(byte[] src){
   UIntPtr bound=ZSTD_compressBound((UIntPtr)src.Length);
   byte[] dst=new byte[(int)bound.ToUInt64()];
   var hs=GCHandle.Alloc(src,GCHandleType.Pinned);var hd=GCHandle.Alloc(dst,GCHandleType.Pinned);
   try{
    UIntPtr got=ZSTD_compress(hd.AddrOfPinnedObject(),(UIntPtr)dst.Length,hs.AddrOfPinnedObject(),(UIntPtr)src.Length,3);
    if(ZSTD_isError(got)!=0)return null;
    Array.Resize(ref dst,(int)got.ToUInt64());return dst;
   }finally{hs.Free();hd.Free();}
  }
  static byte[] ReadAllShared(string file){
   using(var fs=Open(file)){
    long len=fs.Length;if(len>int.MaxValue)return new byte[0];
    byte[] b=new byte[(int)len];int got=0;
    while(got<b.Length){int n=fs.Read(b,got,b.Length-got);if(n<=0)break;got+=n;}
    if(got<b.Length)Array.Resize(ref b,got);
    return b;
   }
  }
  static long FrameBoundary(byte[] b,out string id,out int depth,out bool seeded,List<int> offsets=null){
   id="";depth=-1;seeded=false;int off=0;bool first=true;
   while(off+4<=b.Length){
    int n=FrameSize(b,off,b.Length-off);if(n<=0)break;
    if(offsets!=null)offsets.Add(off);
    if(first){
     byte[] raw=DecodeFrame(b,off,n);
     if(raw!=null){
      string s=Encoding.UTF8.GetString(raw);int nl=s.IndexOf('\n');
      var d=Parse(nl>=0?s.Substring(0,nl):s);
      if(d!=null&&Val(d,"type")=="session"){id=Val(d,"id");depth=IntVal(d,"delegationDepth");seeded=Val(d,"isSeeded")=="true";}
     }
     first=false;
    }
    off+=n;
   }
   return off;
  }
  static void RecoverOpenTurn(byte[] b,List<int> offsets,long boundary,DshLog l){
   var tailFrames=new List<string[]>();
   for(int fi=offsets.Count-1;fi>=0;fi--){
    int start=offsets[fi],end=fi+1<offsets.Count?offsets[fi+1]:(int)boundary;
    byte[] raw=DecodeFrame(b,start,end-start);if(raw==null)continue;
    string s=Encoding.UTF8.GetString(raw);
    string[] lines=s.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
    for(int k=0;k<lines.Length;k++)lines[k]=lines[k].TrimEnd('\r');
    bool closed=false;int startIdx=-1;
    for(int k=lines.Length-1;k>=0;k--){
     string line=lines[k];if(line.IndexOf("\"turn/",StringComparison.Ordinal)<0)continue;
     var d=Parse(line);if(d==null)continue;
     string type=Val(d,"type");
     if(type=="turn/end"){closed=true;break;}
     if(type=="turn/start"){startIdx=k;break;}
    }
    if(closed)return;
    if(startIdx>=0){
     Action<string,string,string> ignore=(a,c,m)=>{};
     for(int k=startIdx;k<lines.Length;k++)if(lines[k]!="")l.Feed(lines[k],ignore);
     for(int j=tailFrames.Count-1;j>=0;j--)foreach(string line in tailFrames[j])if(line!="")l.Feed(line,ignore);
     return;
    }
    tailFrames.Add(lines);
   }
  }
  static string CacheTitle(string id){
   try{
    if(id=="")return "";
    string p=Path.Combine(DshHome(),"storages","session_projcache","sessions",id+".json");
    if(!File.Exists(p))return "";
    using(var fs=Open(p)){
     using(var r=new StreamReader(fs,Encoding.UTF8)){
      var d=Parse(r.ReadToEnd());var rec=d==null?null:d["record"] as D;
      var rows=rec==null?null:rec["rows"] as D;var row=rows==null?null:rows["title"] as D;
      return Val(row,"val");
     }
    }
   }catch(Exception){return "";}
  }
  class DshLog {
   public long pos;
   public int depth=-1;
   public string id="",title="";
   string task="";int turn=-1;string reply="",actualModel="",requestedModel="";bool hasUser,ignored;
   public bool Ignored(){return ignored;}
   public void Seed(string i,int d,string t){
    if(i!="")id=i;depth=d;if(t!="")title=t;if(d!=0)ignored=true;
   }
   public void Feed(string line,Action<string,string,string> emit){
    if(ignored)return;
    var d=Parse(line);if(d==null)return;
    string type=Val(d,"type");
    if(type=="session"){id=Val(d,"id");depth=IntVal(d,"delegationDepth");if(depth!=0)ignored=true;return;}
    if(type=="session/title"){var p=d["data"] as D;string t=Val(p,"title");if(t!="")title=t;return;}
    if(depth!=0)return;
    if(type=="turn/start"){
     var p=d["data"] as D;turn=IntVal(p,"turn");task="";reply="";actualModel="";requestedModel="";hasUser=false;return;
    }
    if(type=="user/message"){
     var p=d["data"] as D;var src=p==null?null:p["source"] as D;
     if(Val(src,"kind")=="user"&&!hasUser){task=ContentText(p,true);hasUser=true;}
     return;
    }
    if(type=="request/context"){
    var p=d["data"] as D;string model=Val(p,"model");if(model!="")requestedModel=model;return;
   }
   if(type=="request/header"){
    var p=d["data"] as D;var h=Child(p,"header");var cfg=Child(h,"config");string model=Val(cfg,"model");if(model!="")requestedModel=model;return;
   }
   if(type=="assistant/message"){
     var p=d["data"] as D;var m=p==null?null:p["message"] as D;
     string model=Val(Child(m,"source"),"model");if(model!="")actualModel=model;string s=ContentText(m,false);if(s!="")reply=s;return;
    }
    if(type=="turn/end"){
     var p=d["data"] as D;int t=IntVal(p,"turn");var reason=p==null?null:p["reason"] as D;string kind=Val(reason,"kind");
     if(hasUser&&(turn<0||t==turn)&&kind=="completed"){
      string name=title;if(name=="")name="对话 "+Short(id,9);
      string body=task;if(body=="")body="本轮回答已结束";
      if(reply!=""&&(task==""||Clean(name).StartsWith(Short(task,14).TrimEnd('…'))))body=reply;
      emit("DSH · "+name,body,actualModel!=""?actualModel:requestedModel);
     }
     if(turn<0||t==turn){hasUser=false;task="";reply="";actualModel="";requestedModel="";}
    }
   }
   public void Read(string file,Action<string,string,string> emit){
    if(ignored)return;
    using(var fs=Open(file)){
     long end=fs.Length;if(end<=pos)return;
     long total=end-pos;if(total>int.MaxValue){pos=end;return;}
     byte[] b=new byte[(int)total];fs.Position=pos;
     int got=0;while(got<b.Length){int n=fs.Read(b,got,b.Length-got);if(n<=0)break;got+=n;}
     if(got<b.Length)Array.Resize(ref b,got);
     int off=0;
     while(off+4<=b.Length){
      int n=FrameSize(b,off,b.Length-off);if(n<=0)break;
      byte[] raw=DecodeFrame(b,off,n);
      if(raw!=null){
       string s=Encoding.UTF8.GetString(raw);int start=0;
       for(int i=0;i<=s.Length;i++){
        if(i==s.Length||s[i]=='\n'){
         string line=s.Substring(start,i-start).TrimEnd('\r');
         if(line!="")Feed(line,emit);
         start=i+1;
        }
       }
      }
      off+=n;pos+=n;
     }
    }
   }
  }
  static Dictionary<string,DshLog> dshLogs=new Dictionary<string,DshLog>();
  static bool dshZstdOk=true;
  static void ScanDsh(bool initial){
   if(!dshZstdOk)return;
   string root=Path.Combine(DshHome(),"sessions");
   try{
    if(!Directory.Exists(root))return;
    foreach(string f in Directory.EnumerateFiles(root,"session*.jsonl.zstd",SearchOption.AllDirectories)){
     try{
      string sid=Path.GetFileName(Path.GetDirectoryName(f));
      DshLog l;
      if(!dshLogs.TryGetValue(f,out l)){
       l=new DshLog();
       if(initial){
        string id;int depth;bool seeded;byte[] all=ReadAllShared(f);
        var offsets=new List<int>();
        long boundary=FrameBoundary(all,out id,out depth,out seeded,offsets);
        l.pos=boundary;l.Seed(id,depth,CacheTitle(id!=""?id:sid));
        if(!l.Ignored())RecoverOpenTurn(all,offsets,boundary,l);
       }else{
        string id;int depth;bool seeded;byte[] all=ReadAllShared(f);
        var offsets=new List<int>();
        long boundary=FrameBoundary(all,out id,out depth,out seeded,offsets);
        if(seeded){l.pos=boundary;l.Seed(id,depth,CacheTitle(id!=""?id:sid));if(!l.Ignored())RecoverOpenTurn(all,offsets,boundary,l);}
        else{l.pos=0;l.Seed("",-1,CacheTitle(sid));}
       }
       dshLogs[f]=l;
      }else if(l.Ignored()){
       continue;
      }else{
       bool reset=false;
       using(var fs=Open(f)){if(fs.Length<l.pos)reset=true;}
       if(reset){
        string id;int depth;bool seeded;byte[] all=ReadAllShared(f);
        var offsets=new List<int>();
        long boundary=FrameBoundary(all,out id,out depth,out seeded,offsets);
        l=new DshLog();l.pos=boundary;l.Seed(id,depth,CacheTitle(id!=""?id:sid));dshLogs[f]=l;
        if(!l.Ignored())RecoverOpenTurn(all,offsets,boundary,l);
        continue;
       }
      }
      l.Read(f,(title,task,model)=>Application.Current.Dispatcher.BeginInvoke(new Action(()=>Push(title,task,model))));
     }catch(IOException){}catch(UnauthorizedAccessException){}
    }
   }catch(DllNotFoundException){dshZstdOk=false;}catch(BadImageFormatException){dshZstdOk=false;}catch(EntryPointNotFoundException){dshZstdOk=false;}
   catch(IOException){}catch(UnauthorizedAccessException){}
  }
  static string ProfileDir=Path.GetDirectoryName(home);
  static string CursorProjects=Path.Combine(ProfileDir,".cursor","projects");
  static string CursorDb=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Cursor","User","globalStorage","state.vscdb");
  static string AntiDb=Path.Combine(ProfileDir,".gemini","antigravity","conversation_summaries.db");
  static Dictionary<string,string[]> cursorMeta=null;
  static bool cursorMetaLoaded=false;
  static void LoadCursorMeta(){
   if(cursorMetaLoaded)return;
   var rows=SqliteQuery(CursorDb,"select composerId,isSubagent,value from composerHeaders");
   if(rows==null)return;
   var map=new Dictionary<string,string[]>();
   foreach(var r in rows){var v=Parse(r[2]);map[r[0]]=new[]{r[1],Val(v,"name")};}
   cursorMeta=map;cursorMetaLoaded=true;
  }
  static string[] CursorMeta(string id){
   LoadCursorMeta();
   string[] m;
   if(cursorMeta!=null&&cursorMeta.TryGetValue(id,out m))return m;
   var rows=SqliteQuery(CursorDb,"select isSubagent,value from composerHeaders where composerId=?",id);
   if(rows!=null&&rows.Length>0){
    var v=Parse(rows[0][1]);m=new[]{rows[0][0],Val(v,"name")};
    if(cursorMeta!=null)cursorMeta[id]=m;
    return m;
   }
   return new[]{"0",""};
  }
  static string CursorUserText(D msg){
   if(msg==null||!msg.ContainsKey("content"))return "";
   object c=msg["content"];string raw="";
   if(c is string)raw=(string)c;
   else{
    var arr=c as System.Collections.ArrayList;
    if(arr!=null){var parts=new List<string>();foreach(var x in arr){var p=x as D;if(p!=null&&Val(p,"type")=="text")parts.Add(Val(p,"text"));}raw=string.Join("\n",parts);}
   }
   int a=raw.IndexOf("<user_query>",StringComparison.Ordinal);if(a<0)return "";
   a+="<user_query>".Length;int b=raw.IndexOf("</user_query>",a,StringComparison.Ordinal);
   string q=Clean(b>a?raw.Substring(a,b-a):raw.Substring(a));
   if(q.StartsWith("Briefly inform the user",StringComparison.OrdinalIgnoreCase))return "";
   if(q.StartsWith("<available_subagent_types>",StringComparison.OrdinalIgnoreCase))return "";
   return q;
  }
  static string CursorAssistantText(D msg){
   if(msg==null||!msg.ContainsKey("content"))return "";
   object c=msg["content"];
   if(c is string)return Clean((string)c);
   var arr=c as System.Collections.ArrayList;if(arr==null)return "";
   var parts=new List<string>();
   foreach(var x in arr){var p=x as D;if(p!=null&&Val(p,"type")=="text"){string s=Val(p,"text");if(s!="")parts.Add(s);}}
   return Clean(string.Join(" ",parts));
  }
  static string CursorFirstPrompt(string file){
   try{
    using(var fs=Open(file)){
     using(var r=new StreamReader(fs,Encoding.UTF8)){
      for(int k=0;k<12;k++){
       string line=r.ReadLine();if(line==null)break;
       var d=Parse(line);if(d==null||Val(d,"role")!="user")continue;
       string q=CursorUserText(d["message"] as D);if(q!="")return q;
      }
     }
    }
   }catch(Exception){}
   return "";
  }
  class CursorLog {
   public long pos;public bool ignore;
   public string id="",title="",task="",reply="";
   public void Feed(string line,Action<string,string> emit,bool quiet){
    var d=Parse(line);if(d==null)return;
    string type=Val(d,"type");
    if(type=="turn_ended"){
     if(Val(d,"status")=="success"&&task!=""){
      string name=title==""?"Cursor 对话":title;
      string body=task;
      if(reply!=""&&Clean(name).StartsWith(Short(task,14).TrimEnd('…')))body=reply;
      if(!quiet)emit(name,body);
     }
     task="";reply="";return;
    }
    string role=Val(d,"role");
    if(role=="user"){
     string q=CursorUserText(d["message"] as D);
     if(q!=""&&task==""){task=q;if(title=="")title=q;}
    }else if(role=="assistant"){
     string a=CursorAssistantText(d["message"] as D);if(a!="")reply=a;
    }
   }
   public void Read(string file,Action<string,string> emit){
    if(ignore)return;
    using(var fs=Open(file)){
     long end=fs.Length;if(end<=pos)return;long total=end-pos;if(total>int.MaxValue){pos=end;return;}
     byte[] b=new byte[(int)total];fs.Position=pos;int got=0;
     while(got<b.Length){int n=fs.Read(b,got,b.Length-got);if(n<=0)break;got+=n;}
     int start=0;
     for(int i=0;i<got;i++){
      if(b[i]!=10)continue;
      string line=Encoding.UTF8.GetString(b,start,i-start).TrimEnd('\r');
      if(line!="")Feed(line,emit,false);
      pos+=(i-start+1);start=i+1;
     }
    }
   }
   public void Recover(string file){
    if(ignore)return;
    using(var fs=Open(file)){
     using(var r=new StreamReader(fs,Encoding.UTF8,true,4096,true)){
      string s;while((s=r.ReadLine())!=null)Feed(s,(a,b)=>{},true);
     }
     pos=fs.Length;
    }
   }
  }
  static Dictionary<string,CursorLog> cursorLogs=new Dictionary<string,CursorLog>();
  static void ScanCursor(bool initial){
   try{
    if(!Directory.Exists(CursorProjects))return;
    foreach(string proj in Directory.EnumerateDirectories(CursorProjects)){
     string tr=Path.Combine(proj,"agent-transcripts");
     if(!Directory.Exists(tr))continue;
     foreach(string sess in Directory.EnumerateDirectories(tr)){
      foreach(string file in Directory.EnumerateFiles(sess,"*.jsonl")){
       try{
        string id=Path.GetFileNameWithoutExtension(file);
        CursorLog l;
        if(!cursorLogs.TryGetValue(file,out l)){
         var meta=CursorMeta(id);
         if(meta[0]=="1"){cursorLogs[file]=new CursorLog{ignore=true};continue;}
         string title=meta[1];if(title=="")title=CursorFirstPrompt(file);
         l=new CursorLog{id=id,title=title};
         if(initial){
          using(var fs=Open(file)){l.pos=fs.Length;}
          if(DateTime.UtcNow-File.GetLastWriteTimeUtc(file)<TimeSpan.FromHours(6))l.Recover(file);
         }
         cursorLogs[file]=l;
        }else if(l.ignore)continue;
        else{
         long flen=new FileInfo(file).Length;
         if(flen==l.pos)continue;
         if(flen<l.pos){cursorLogs[file]=new CursorLog{ignore=true};continue;}
        }
        CursorLog state=l;
        state.Read(file,(title,body)=>{
         string fresh=CursorMeta(state.id)[1];if(fresh!="")title=fresh;
         if(title=="")title="对话";
         string cardTitle="Cursor · "+title;
         Application.Current.Dispatcher.BeginInvoke(new Action(()=>Push(cardTitle,body)));
        });
       }catch(IOException){}catch(UnauthorizedAccessException){}
      }
     }
    }
   }catch(IOException){}catch(UnauthorizedAccessException){}
  }
  static Dictionary<string,bool> antiActive=new Dictionary<string,bool>();
  static string AntiPrompt(string id){
   try{
    string p=Path.Combine(ProfileDir,".gemini","antigravity","brain",id,".system_generated","logs","transcript_full.jsonl");
    if(!File.Exists(p))return "";
    long len=new FileInfo(p).Length;int take=(int)Math.Min(len,512*1024);if(take<=0)return "";
    byte[] b=new byte[take];
    using(var fs=Open(p)){
     fs.Position=len-take;int got=0;while(got<take){int n=fs.Read(b,got,take-got);if(n<=0)break;got+=n;}
     if(got<take)Array.Resize(ref b,got);
    }
    string s=Encoding.UTF8.GetString(b);string[] lines=s.Split('\n');
    for(int i=lines.Length-1;i>=0;i--){
     string line=lines[i].Trim();if(line==""||line.IndexOf("\"USER_INPUT\"",StringComparison.Ordinal)<0)continue;
     var d=Parse(line);if(d==null||Val(d,"type")!="USER_INPUT")continue;
     string c=Val(d,"content");int a=c.IndexOf("<USER_REQUEST>",StringComparison.Ordinal);
     if(a>=0){
      int st=a+"<USER_REQUEST>".Length;int e=c.IndexOf("</USER_REQUEST>",st,StringComparison.Ordinal);
      if(e>st){string q=Clean(c.Substring(st,e-st));if(q!="")return q;}
     }
     string raw=Clean(c);if(raw!="")return raw;
    }
    return "";
   }catch(Exception){return "";}
  }
  static bool AntiIsActive(string status){
   return status=="CASCADE_RUN_STATUS_RUNNING"||status=="CASCADE_RUN_STATUS_BUSY";
  }
  static bool AntiIsIdle(string status,bool notIdle,bool killed){
   return status=="CASCADE_RUN_STATUS_IDLE"&&!notIdle&&!killed;
  }
  static void ScanAnti(bool initial){
   if(!File.Exists(AntiDb))return;
   string sql="select conversation_id,title,status,not_fully_idle,killed from conversation_summaries";
   var rows=SqliteQuery(AntiDb,sql);
   if(rows==null)rows=SqliteQueryImmutable(AntiDb,sql);
   if(rows==null)return;
   foreach(var r in rows){
    string id=r[0],title=r[1],status=r[2];bool notIdle=r[3]=="1",killed=r[4]=="1";
    bool activeNow=AntiIsActive(status);
    bool idleNow=AntiIsIdle(status,notIdle,killed);
    bool prevActive=false,had=antiActive.TryGetValue(id,out prevActive);
    if(initial||!had){
     antiActive[id]=activeNow;continue;
    }
    if(activeNow)antiActive[id]=true;
    else if(idleNow){
     if(prevActive){
      string name=title==""?"反重力对话":title;
      string body=AntiPrompt(id);if(body=="")body="本轮回答已结束";
      Application.Current.Dispatcher.BeginInvoke(new Action(()=>Push("反重力 · "+name,body)));
     }
     antiActive[id]=false;
    }else if(status=="CASCADE_RUN_STATUS_CANCELING"||killed)antiActive[id]=false;
   }
  }
  static Dictionary<string,Log> logs=new Dictionary<string,Log>();
  static void Scan(bool initial){
   try{Titles();}catch(IOException){}
  foreach(string f in Directory.EnumerateFiles(Path.Combine(home,"sessions"),"rollout-*.jsonl",SearchOption.AllDirectories)){
   try{
    Log l;if(!logs.TryGetValue(f,out l))logs[f]=l=new Log();
    l.Read(f,initial,(title,task)=>Application.Current.Dispatcher.BeginInvoke(new Action(()=>Push(title,task))));
   }catch(IOException){}catch(UnauthorizedAccessException){}
   }
   ScanDsh(initial);
   ScanCursor(initial);
   ScanAnti(initial);
   if(Application.Current!=null)ScanQuota();
  }
 static Brush B(string c){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));}
 static void Put(Canvas c,UIElement e,double x,double y){Canvas.SetLeft(e,x);Canvas.SetTop(e,y);c.Children.Add(e);}
 static void Box(Canvas c,double x,double y,double w,double h,string color,double radius,double border,string stroke){
  Put(c,new Shape.Rectangle{Width=w,Height=h,RadiusX=radius,RadiusY=radius,Fill=B(color),Stroke=B(stroke),StrokeThickness=border},x,y);
 }
 static void Label(Canvas c,string s,double x,double y,double size,double max,string color,double stroke,string inkColor=null){
  var ft=new FormattedText(s,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,new Typeface(new FontFamily("Microsoft YaHei UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),size,B(color),1.0);
  var g=ft.BuildGeometry(new Point(0,0));var b=g.Bounds;if(b.IsEmpty)return;
  double scale=Math.Min(1,max/b.Width);
  g.Transform=new MatrixTransform(scale,0,0,scale,-(b.X+b.Width/2)*scale,-(b.Y+b.Height/2)*scale);
  string inkColorValue=inkColor==null?"#181332":inkColor;
  if(stroke>0)Put(c,new Shape.Path{Data=g,Stroke=B(inkColorValue),Fill=B(inkColorValue),StrokeThickness=stroke,StrokeLineJoin=PenLineJoin.Round},x,y+stroke*.32);
  Put(c,new Shape.Path{Data=g,Fill=B(color)},x,y);
 }
 class Theme {
  public string Bg,Ray,Ink,Headline,Accent,Badge1,Badge2,CardBg,CardText,Sticker;
  public bool Bubbles;
  public BitmapSource Mascot;
 }
 class OrbitMascot {
  public Canvas Group;
  public RotateTransform Tilt;
  public double Size;
 }
 static Theme gptTheme,dshTheme,cursorTheme,antiTheme;
 static BitmapSource LoadAsset(string name){
  try{
   string p=Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),name);
   if(!File.Exists(p))return null;
   var b=new BitmapImage();
   b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(p);b.EndInit();b.Freeze();return b;
  }catch(Exception){return null;}
 }
 static Theme GetTheme(string src){
  if(src=="dsh"){
   if(dshTheme==null)dshTheme=new Theme{Bg="#0B3FB5",Ray="#1A56DB",Ink="#061747",Headline="#A8F8FF",Accent="#63F4FF",Badge1="#FFE566",Badge2="#63F4FF",CardBg="#F3FBFF",CardText="#0A3C9C",Sticker="#F1FDFF",Bubbles=true,Mascot=LoadAsset("pet-dsh.png")};
   return dshTheme;
  }
  if(src=="cursor"){
   if(cursorTheme==null)cursorTheme=new Theme{Bg="#2B111B",Ray="#7A2236",Ink="#180B10",Headline="#FFD77A",Accent="#E8B555",Badge1="#E8B555",Badge2="#F8E6B8",CardBg="#FFF6E6",CardText="#7B2034",Sticker="#FFF1D2",Bubbles=false,Mascot=LoadAsset("pet-cursor.png")};
   return cursorTheme;
  }
  if(src=="antigravity"){
   if(antiTheme==null)antiTheme=new Theme{Bg="#4A1F8A",Ray="#7C45D9",Ink="#250B4D",Headline="#FFD6F4",Accent="#8FF0FF",Badge1="#FF9BDD",Badge2="#A88CFF",CardBg="#FFF4FD",CardText="#7B1E9B",Sticker="#FCEDFF",Bubbles=false,Mascot=LoadAsset("pet-antigravity.png")};
   return antiTheme;
  }
  if(gptTheme==null)gptTheme=new Theme{Bg="#5A35D8",Ray="#7951F4",Ink="#181332",Headline="#FFEB45",Accent="#54F5E0",Badge1="#FF476B",Badge2="#54F5E0",CardBg="#FFFCED",CardText="#5024BC",Sticker="#FFF8E8",Bubbles=false,Mascot=LoadAsset("pet-gpt.png")};
  return gptTheme;
 }
 static string SourceLabel(string src){
  if(src=="dsh")return "DSH";
  if(src=="cursor")return "Cursor";
  if(src=="antigravity")return "反重力";
  return "GPT";
 }
 static string[] CardFromEmit(string title,string task,string model=""){
  string src="gpt",name=title;
  if(title.StartsWith("GPT 中断 · "))return new[]{"gpt",title.Substring("GPT 中断 · ".Length),task,"interrupt"};
  if(title.StartsWith("DSH · ")){src="dsh";name=title.Substring("DSH · ".Length);}
  else if(title.StartsWith("GPT · ")){src="gpt";name=title.Substring("GPT · ".Length);}
  else if(title.StartsWith("Cursor · ")){src="cursor";name=title.Substring("Cursor · ".Length);}
  else if(title.StartsWith("反重力 · ")){src="antigravity";name=title.Substring("反重力 · ".Length);}
  return model==""?new[]{src,name,task}:new[]{src,name,task,"","",model};
 }
 static void Push(string title,string task,string model=""){
  if(demoRunning)return;
  cards.Insert(0,CardFromEmit(title,task,model));page=0;Show();
 }
 static string PrimarySource(){
  foreach(string key in new[]{"gpt","dsh","cursor","antigravity"})
   foreach(var card in cards)if(card[0]==key)return key;
  return "gpt";
 }
 static Canvas MascotGroup(string src,string family,Theme th,double d){
  var g=new Canvas{Width=d,Height=d};
  double cx=d/2,cy=d/2;
  double off=d*.026;
  Put(g,new Shape.Ellipse{Width=d,Height=d,Fill=B(th.Ink),Opacity=.22},cx-d/2+off,cy-d/2+off*1.45);
  Put(g,new Shape.Ellipse{Width=d,Height=d,Fill=B(th.Sticker),Stroke=B(th.Ink),StrokeThickness=Math.Max(6,d*.026)},cx-d/2,cy-d/2);
  var selectedMascot=MascotFor(src,family,th);
  if(selectedMascot!=null){
   double box=d-20;double iw=selectedMascot.PixelWidth,ih=selectedMascot.PixelHeight;
   double sc=Math.Min(box/iw,box/ih),w=iw*sc,h=ih*sc;
   Put(g,new Image{Source=selectedMascot,Width=w,Height=h,Stretch=Stretch.Uniform},cx-w/2,cy-h/2);
  }else Label(g,SourceLabel(src),cx,cy,Math.Max(30,d/4.2),d-40,th.CardText,0,th.Ink);
  return g;
 }
 static void PutMascot(Canvas c,string src,string family,Theme th,double cx,double cy,double d){
  Put(c,MascotGroup(src,family,th,d),cx-d/2,cy-d/2);
 }
 static void OrbitPoint(double u,out double x,out double y){
  const double cx=800,cy=450,hw=655,hh=315,r=150;
  double lw=2*(hw-r),lh=2*(hh-r),arc=Math.PI*r/2;
  double per=2*lw+2*lh+4*arc;
  double s=(((u%1.0)+1.0)%1.0)*per;
  if(s<lw){x=cx-hw+r+s;y=cy-hh;return;}s-=lw;
  if(s<arc){double a=-Math.PI/2+s/r;x=cx+hw-r+r*Math.Cos(a);y=cy-hh+r+r*Math.Sin(a);return;}s-=arc;
  if(s<lh){x=cx+hw;y=cy-hh+r+s;return;}s-=lh;
  if(s<arc){double a=s/r;x=cx+hw-r+r*Math.Cos(a);y=cy+hh-r+r*Math.Sin(a);return;}s-=arc;
  if(s<lw){x=cx+hw-r-s;y=cy+hh;return;}s-=lw;
  if(s<arc){double a=Math.PI/2+s/r;x=cx-hw+r+r*Math.Cos(a);y=cy+hh-r+r*Math.Sin(a);return;}s-=arc;
  if(s<lh){x=cx-hw;y=cy+hh-r-s;return;}s-=lh;
  double a2=Math.PI+s/r;x=cx-hw+r+r*Math.Cos(a2);y=cy-hh+r+r*Math.Sin(a2);
 }
 static void UpdateOrbiters(double t){
  int n=orbiters.Count;if(n==0)return;
  double lap=30.0;
  for(int i=0;i<n;i++){
   var m=orbiters[i];
   double u=((t/lap+i/(double)n)%1.0+1.0)%1.0;
   double x,y;OrbitPoint(u,out x,out y);
   double bob=7.0*Math.Sin(2*Math.PI*t/2.9+i*1.7);
   double dx=x-800,dy=y-450,len=Math.Sqrt(dx*dx+dy*dy);if(len<1)len=1;
   x+=dx/len*bob;y+=dy/len*bob;
   Canvas.SetLeft(m.Group,x-m.Size/2);Canvas.SetTop(m.Group,y-m.Size/2);
   m.Tilt.Angle=4.0*Math.Sin(2*Math.PI*t/3.3+i*1.1);
  }
 }
 static Canvas Art(){
  var counts=new Dictionary<string,int>();
  foreach(var card in cards){int v;counts.TryGetValue(card[0],out v);counts[card[0]]=v+1;}
  var present=new List<string>();
  foreach(string key in new[]{"gpt","dsh","cursor","antigravity"})if(counts.ContainsKey(key)&&counts[key]>0)present.Add(key);
  if(present.Count==0)present.Add("gpt");
  var slots=new List<string[]>();
  foreach(string source in present){
   foreach(string f in cards.Where(x=>x[0]==source).Select(MascotFamily).Distinct())slots.Add(new[]{source,f});
  }
  if(slots.Count==0)slots.Add(new[]{"gpt","gpt"});
  int mascots=slots.Count;
  var th=GetTheme(present[0]);
  Canvas c=new Canvas{Width=1600,Height=900,Background=B(th.Bg),ClipToBounds=true};
  var bg=new Canvas{Width=1600,Height=900};
  var seq=new List<string>();
  foreach(string key in present){int n=counts.ContainsKey(key)?counts[key]:0;for(int k=0;k<n;k++)seq.Add(key);}
  if(seq.Count==0)seq.Add(present[0]);
  int sectors=present.Count==1?24:seq.Count*Math.Max(1,(int)Math.Ceiling(24.0/seq.Count));
  double step=Math.PI*2/sectors;
  for(int j=0;j<sectors;j++){
   string skey=present.Count==1?present[0]:seq[j%seq.Count];
   var st=GetTheme(skey);
   var sec=new Shape.Polygon{Fill=B(st.Bg)};
   sec.Points.Add(new Point(800,430));
   foreach(double a in new[]{j*step-.002,(j+1)*step+.002})sec.Points.Add(new Point(800+1400*Math.Cos(a),430+1400*Math.Sin(a)));
   bg.Children.Add(sec);
   var ray=new Shape.Polygon{Fill=B(st.Ray)};
   ray.Points.Add(new Point(800,430));
   foreach(double a in new[]{j*step,(j+.48)*step})ray.Points.Add(new Point(800+1300*Math.Cos(a),430+1300*Math.Sin(a)));
   bg.Children.Add(ray);
  }
  Put(c,bg,0,0);
  var rt=new RotateTransform(0,800,430);bg.RenderTransform=rt;bgRotator=rt;
  if(th.Bubbles){
   double[][] bubbles=new double[][]{
    new double[]{88,84,44},new double[]{128,214,22},new double[]{78,346,34},new double[]{158,482,16},
    new double[]{64,690,26},new double[]{1510,640,18},new double[]{1528,806,38},new double[]{1498,420,30},
    new double[]{1546,238,22},new double[]{300,88,16},new double[]{1180,88,20},new double[]{1560,92,18}
   };
   foreach(var b in bubbles){
    double s=b[2];
    Put(c,new Shape.Ellipse{Width=s,Height=s,Fill=B(th.Headline),Stroke=B(th.Ink),StrokeThickness=5,Opacity=.92},b[0],b[1]);
    Put(c,new Shape.Ellipse{Width=s*.24,Height=s*.24,Fill=B("#FFFFFF"),Opacity=.85},b[0]+s*.2,b[1]+s*.18);
   }
  }else{
   for(int j=0;j<16;j++){
    double x=j%2==0?84:1516,y=60+106*(j/2);
    var star=new Shape.Polygon{Fill=B(j%3==0?th.Headline:th.Accent),Stroke=B(th.Ink),StrokeThickness=5};
    for(int i=0;i<8;i++){double a=i*Math.PI/4+.22,r=i%2==0?36:12;star.Points.Add(new Point(x+r*Math.Cos(a),y+r*Math.Sin(a)));}
    c.Children.Add(star);
   }
  }
  orbiters=new List<OrbitMascot>();
  if(mascots>=3){
   for(int i=0;i<mascots;i++){
    double d=mascots<=4?220:Math.Max(110,220.0*4/mascots);
    var g=MascotGroup(slots[i][0],slots[i][1],GetTheme(slots[i][0]),d);
    g.RenderTransformOrigin=new Point(.5,.5);
    var tilt=new RotateTransform(0);
    g.RenderTransform=tilt;
    Put(c,g,0,0);
    orbiters.Add(new OrbitMascot{Group=g,Tilt=tilt,Size=d});
   }
   double t0=Application.Current==null?0.0:(DateTime.UtcNow-animStart).TotalSeconds;
   UpdateOrbiters(t0);
  }
  bool hasQuota=cards.Any(IsQuota);bool allQuota=hasQuota&&cards.All(IsQuota);
  bool hasInterrupt=cards.Any(IsInterrupt);bool allInterrupt=hasInterrupt&&cards.All(IsInterrupt);
  string banner=allInterrupt?"回答中断！":(hasInterrupt?"任务状态提醒":(allQuota?(cards.All(x=>x[1].Contains("已刷新"))?"额度已刷新！":"刷新时间到！"):(hasQuota?"任务与额度提醒":"回答完成！")));
  string tag;
  if(present.Count==1)tag=SourceLabel(present[0])+"   /   "+cards.Count+((hasQuota||hasInterrupt)?" 条新提醒":" 条新回答");
  else{
   var parts=new List<string>();
   foreach(string key in present)parts.Add(SourceLabel(key)+" "+counts[key]);
   tag=string.Join("   ·   ",parts.ToArray());
  }
  string dark="#141021";
  if(mascots==1){
   Box(c,520,22,560,64,th.Ink,30,0,th.Ink);
   Label(c,tag,800,54,33,500,th.Accent,0,th.Ink);
   Label(c,banner,700,208,202,980,th.Headline,25,th.Ink);
  }else{
   Box(c,330,22,940,64,dark,30,0,dark);
   Label(c,tag,800,54,34,880,"#FFF5D6",0,dark);
   Label(c,banner,800,208,202,900,"#FFFFFF",25,dark);
  }
  if(mascots<3){
   double[][] spots;
   if(mascots==1)spots=new[]{new double[]{1400,182,352}};
   else spots=new[]{new double[]{170,180,300},new double[]{1430,180,300}};
   for(int i=0;i<mascots;i++)PutMascot(c,slots[i][0],slots[i][1],GetTheme(slots[i][0]),spots[i][0],spots[i][1],spots[i][2]);
  }
  bool narrow=mascots>=3;
  int count=Math.Min(2,cards.Count-page*2);
  double cardX=narrow?325:145,cardW=narrow?950:1310;
  double badgeX=cardX+35,numX=badgeX+65;
  double titleX=narrow?880:860,titleMax=narrow?720:1060;
  double bodyMax=narrow?880:1220;
  for(int i=0;i<count;i++){
   var row=cards[page*2+i];var ct=GetTheme(row[0]);
   double h=count==1?405:202,y=348+i*222;
   Box(c,cardX+10,y+12,cardW,h,ct.Ink,38,0,ct.Ink);Box(c,cardX,y,cardW,h,ct.CardBg,38,9,ct.Ink);
   Box(c,badgeX,y+20,130,66,i==0?ct.Badge1:ct.Badge2,25,5,ct.Ink);
   Label(c,IsInterrupt(row)?"中断":"#"+(cards.Count-page*2-i).ToString("00"),numX,y+53,37,105,ct.Ink,0,ct.Ink);
   string family=ModelFamily(CardModel(row));string srcTag=SourceLabel(row[0])+(family==""?"":" / "+ModelLabel(family))+" · ";
   Label(c,Short(srcTag+row[1],20),titleX,y+55,65,titleMax,ct.Ink,0,ct.Ink);
   string s=Short(row[2],count==1?32:21);
   if(count==1&&new StringInfo(s).LengthInTextElements>16){
    var str=new StringInfo(s);
    Label(c,str.SubstringByTextElements(0,16),800,y+182,94,bodyMax,ct.CardText,0,ct.Ink);
    Label(c,str.SubstringByTextElements(16),800,y+310,94,bodyMax,ct.CardText,0,ct.Ink);
   }else Label(c,s,800,y+(count==1?245:141),count==1?125:81,bodyMax,ct.CardText,0,ct.Ink);
  }
  Label(c,(cards.Count>2?(page+1)+" / "+((cards.Count+1)/2)+"   自动轮播     ":"")+"点击任意位置关闭全部提醒",800,837,44,1350,"#FFFFFF",10,mascots>1?dark:th.Ink);
  return c;
 }
 static void Show(){
  if(win==null){
   win=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Topmost=true,ShowInTaskbar=false,Background=B("#6441DB"),Left=0,Top=0,Width=SystemParameters.PrimaryScreenWidth,Height=SystemParameters.PrimaryScreenHeight,ShowActivated=false};
   win.PreviewMouseDown+=(s,e)=>{demoRunning=false;if(demoTimer!=null){demoTimer.Stop();demoTimer=null;}cards.Clear();win.Hide();};
   win.Closing+=(s,e)=>{if(cards.Count>0)e.Cancel=true;};
  }
  var z=new ScaleTransform(1,1);
  win.Background=B(GetTheme(PrimarySource()).Bg);
  win.Content=new Viewbox{Child=Art(),Stretch=Stretch.Uniform,RenderTransformOrigin=new Point(.5,.5),RenderTransform=z};
  win.Show();win.Topmost=true;
  var a=new DoubleAnimation(.3,1,TimeSpan.FromMilliseconds(620)){EasingFunction=new BackEase{Amplitude=1.7,EasingMode=EasingMode.EaseOut}};
  z.BeginAnimation(ScaleTransform.ScaleXProperty,a);z.BeginAnimation(ScaleTransform.ScaleYProperty,a);
  tick=0;
 }
 const string runPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
 static string Command {
  get { return "\""+System.Reflection.Assembly.GetExecutingAssembly().Location+"\" resume"; }
 }
 static bool RunRegistered(){
  try{
   using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runPath))
    return key!=null && String.Equals(key.GetValue("CodexPop") as string,Command,StringComparison.OrdinalIgnoreCase);
  }catch(Exception){return false;}
 }
 static void WriteState(bool on){
  string dir=Path.GetDirectoryName(statePath);
  if(!Directory.Exists(dir))Directory.CreateDirectory(dir);
  File.WriteAllText(statePath,on?"on":"off");
 }
 static bool Enabled(){
  try{
   if(File.Exists(statePath)){
    string s=File.ReadAllText(statePath).Trim().ToLowerInvariant();
    if(s=="on"||s=="1"||s=="true")return true;
    if(s=="off"||s=="0"||s=="false")return false;
   }
  }catch(Exception){}
  bool legacy=RunRegistered();
  if(legacy){try{WriteState(true);}catch(Exception){}}
  return legacy;
 }
 static void Remember(bool enabled){
  WriteState(enabled);
  using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runPath)){
   if(enabled)key.SetValue("CodexPop",Command);
   else key.DeleteValue("CodexPop",false);
  }
 }
 static int Preview(){
  foreach(string source in new[]{"gpt","dsh","cursor","antigravity"}){
   cards.Clear();page=0;
   cards.Add(new[]{source,"作品集小剧场","搭建第五幕的复古电脑"});
   cards.Add(new[]{source,"超合金鲸鱼娘","给钢盆加上碰撞音效"});
   Canvas c=Art();c.Measure(new Size(1600,900));c.Arrange(new Rect(0,0,1600,900));
   var bitmap=new RenderTargetBitmap(800,450,48,48,PixelFormats.Pbgra32);bitmap.Render(c);
   var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));
   using(var f=File.Create("harnesspop-"+source+".png"))enc.Save(f);
  }
  return 0;
 }
 [STAThread] static int Main(string[] args){
  string mode=args.FirstOrDefault();
  if(mode==null)mode="resume";
  if(mode=="preview")return Preview(); if(mode=="test")return Test();
  if(mode=="quota-confirmed")return ConfirmQuota(args);
  if(mode=="saved")return Enabled()?0:2;
  if(mode=="on"||mode=="off"){
   try{Remember(mode=="on");}
   catch(UnauthorizedAccessException){return 9;}
   catch(System.Security.SecurityException){return 9;}
   catch(IOException){return 9;}
  }
  if(mode=="resume"){
   if(!Enabled())return 2;
   mode="on";
  }
  if(mode=="off"||mode=="status"){
   EventWaitHandle ev;if(!EventWaitHandle.TryOpenExisting(stopName,out ev))return mode=="off"?0:2;
   if(mode=="off")ev.Set();return 0;
  }
  if(mode!="on")return 3;
  bool fresh;
  using(var stop=new EventWaitHandle(false,EventResetMode.ManualReset,stopName,out fresh)){
   if(!fresh)return 0;
   EventWaitHandle demo=null;
   try{demo=new EventWaitHandle(false,EventResetMode.AutoReset,demoName);}catch{}
   var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
   Scan(true);
   var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
   timer.Tick+=(s,e)=>{
    if(stop.WaitOne(0)){cards.Clear();app.Shutdown();return;}
    CheckQuotaInbox();
    if(demo!=null&&demo.WaitOne(0)){RunDemo();return;}
    if(cards.Count>2 && ++tick>=20){page=(page+1)%((cards.Count+1)/2);Show();}
   };
   timer.Start();
   var anim=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(33)};
   anim.Tick+=(s,e)=>{
    if(win==null||!win.IsVisible)return;
    double t=(DateTime.UtcNow-animStart).TotalSeconds;
    if(bgRotator!=null)bgRotator.Angle=(t*360.0/26.0)%360.0;
    UpdateOrbiters(t);
   };
   anim.Start();
   ThreadPool.QueueUserWorkItem(_=>{while(!stop.WaitOne(1200)){try{Scan(false);}catch(IOException){}catch(UnauthorizedAccessException){}}});
   return app.Run();
  }
 }
 static void RunDemo(){
  if(demoTimer!=null){demoTimer.Stop();demoTimer=null;}
  demoRunning=true;
  cards.Clear();page=0;
  string[][] steps={
   new[]{"gpt","插件开发","模拟 GPT 完成提醒"},
   new[]{"dsh","轨道背景制作","模拟 DSH 完成提醒"},
   new[]{"cursor","音游背景制作","模拟 Cursor 完成提醒"},
   new[]{"antigravity","课程作业辅助","模拟反重力完成提醒"}
  };
  cards.Insert(0,steps[0]);Show();
  int idx=1;
  demoTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1400)};
  demoTimer.Tick+=(s,e)=>{
   var self=(DispatcherTimer)s;
   if(cards.Count==0||idx>=steps.Length){self.Stop();if(ReferenceEquals(demoTimer,self))demoTimer=null;return;}
   cards.Insert(0,steps[idx++]);page=0;Show();
  };
  demoTimer.Start();
 }
 static void AppendTestFrame(string f,string s){
  byte[] z=CompressFrame(Encoding.UTF8.GetBytes(s+"\n"));if(z==null)throw new Exception("zstd compress failed");
  using(var fs=new FileStream(f,FileMode.Append,FileAccess.Write,FileShare.ReadWrite)){fs.Write(z,0,z.Length);}
 }
 static string TestTemp(){
  try{return Path.GetTempFileName();}
  catch(Exception){
   string d=Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
   string f=Path.Combine(d,"cptest-"+Guid.NewGuid().ToString("N")+".tmp");
   File.WriteAllBytes(f,new byte[0]);return f;
  }
 }
 static int Test(){
  string tmp=TestTemp(),tmp2=TestTemp(),tmp3=TestTemp(),tmp4=TestTemp();
  try{
   var log=new Log();
   Action<string,string> add=(a,b)=>cards.Add(CardFromEmit(a,b));
   string meta="{\"type\":\"session_meta\",\"payload\":{\"originator\":\"Codex Desktop\",\"thread_source\":\"user\",\"id\":\"test\"}}\n";
   string msg="{\"type\":\"event_msg\",\"payload\":{\"type\":\"item_completed\",\"turn_id\":\"abc\",\"item\":{\"type\":\"UserMessage\",\"content\":[{\"text\":\"检查轨道背景的节奏同步\"}]}}}\n";
   string done="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"abc\"}}\n";
   names["test"]="音游背景制作";
   File.WriteAllText(tmp,meta+done+msg);log.Read(tmp,true,add);
   if(cards.Count!=0)return 4;
   File.AppendAllText(tmp,done.Substring(0,20));log.Read(tmp,false,add);
   if(cards.Count!=0)return 7;
   File.AppendAllText(tmp,done.Substring(20));log.Read(tmp,false,add);log.Read(tmp,false,add);
   if(cards.Count!=1||cards[0][0]!="gpt"||cards[0][2]!="检查轨道背景的节奏同步")return 5;
   names["test"]="插件开发";
   File.AppendAllText(tmp,msg.Replace("检查轨道背景的节奏同步","制作全屏卡通提醒")+done);log.Read(tmp,false,add);
   if(cards.Count!=2||cards[1][0]!="gpt"||cards[1][1]!="插件开发")return 6;
   File.WriteAllText(tmp,meta.Replace("user","guardian_review")+msg+done);
   new Log().Read(tmp,false,add);
   if(cards.Count!=2)return 8;

   File.WriteAllBytes(tmp2,new byte[0]);
   var dshOut=new List<string[]>();
   Action<string,string,string> dadd=(a,b,m)=>dshOut.Add(CardFromEmit(a,b,m));
   string[] first={
    "{\"type\":\"session\",\"id\":\"test-dsh\",\"delegationDepth\":0}",
    "{\"type\":\"session/title\",\"seq\":1,\"data\":{\"title\":\"测试 DSH 标题\"}}",
    "{\"type\":\"turn/start\",\"seq\":2,\"data\":{\"turn\":1}}",
    "{\"type\":\"user/message\",\"seq\":3,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"监听 DSH 完成\"}],\"source\":{\"kind\":\"user\"}}}",
    "{\"type\":\"user/message\",\"seq\":4,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"<system-reminder>不应显示</system-reminder>\"}],\"source\":{\"kind\":\"runtime-context\"}}}",
    "{\"type\":\"assistant/message\",\"seq\":5,\"data\":{\"message\":{\"content\":[{\"type\":\"reasoning\",\"text\":\"思考\"},{\"type\":\"text\",\"text\":\"已经完成 DSH 检查\"}]}}}"
   };
   foreach(string s in first)AppendTestFrame(tmp2,s);
   var dl=new DshLog();dl.Read(tmp2,dadd);
   if(dshOut.Count!=0)return 10;
   AppendTestFrame(tmp2,"{\"type\":\"turn/end\",\"seq\":6,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}");
   dl.Read(tmp2,dadd);
   if(dshOut.Count!=1||dshOut[0][0]!="dsh"||dshOut[0][1]!="测试 DSH 标题"||dshOut[0][2]!="监听 DSH 完成")return 11;
   dl.Read(tmp2,dadd);
   if(dshOut.Count!=1)return 12;
   foreach(string s in new[]{
    "{\"type\":\"turn/start\",\"seq\":7,\"data\":{\"turn\":2}}",
    "{\"type\":\"user/message\",\"seq\":8,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"第二轮\"}],\"source\":{\"kind\":\"user\"}}}",
    "{\"type\":\"turn/end\",\"seq\":9,\"data\":{\"turn\":2,\"reason\":{\"kind\":\"aborted\"}}}"
   })AppendTestFrame(tmp2,s);
   dl.Read(tmp2,dadd);
   if(dshOut.Count!=1)return 13;
   foreach(string s in new[]{
    "{\"type\":\"session/title\",\"seq\":10,\"data\":{\"title\":\"第三轮问题\"}}",
    "{\"type\":\"turn/start\",\"seq\":11,\"data\":{\"turn\":3}}",
    "{\"type\":\"user/message\",\"seq\":12,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"第三轮问题\"}],\"source\":{\"kind\":\"user\"}}}",
    "{\"type\":\"assistant/message\",\"seq\":13,\"data\":{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"第三轮回答开头\"}]}}}",
    "{\"type\":\"turn/end\",\"seq\":14,\"data\":{\"turn\":3,\"reason\":{\"kind\":\"completed\"}}}",
    "{\"type\":\"turn/start\",\"seq\":15,\"data\":{\"turn\":4}}",
    "{\"type\":\"user/message\",\"seq\":16,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"系统注入\"}],\"source\":{\"kind\":\"runtime-context\"}}}",
    "{\"type\":\"turn/end\",\"seq\":17,\"data\":{\"turn\":4,\"reason\":{\"kind\":\"completed\"}}}"
   })AppendTestFrame(tmp2,s);
   dl.Read(tmp2,dadd);
   if(dshOut.Count!=2||dshOut[1][2]!="第三轮回答开头")return 14;
   foreach(string s in new[]{
    "{\"type\":\"session\",\"id\":\"child-dsh\",\"delegationDepth\":1}",
    "{\"type\":\"session/title\",\"seq\":1,\"data\":{\"title\":\"子代理\"}}",
    "{\"type\":\"turn/start\",\"seq\":2,\"data\":{\"turn\":1}}",
    "{\"type\":\"user/message\",\"seq\":3,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"子任务\"}],\"source\":{\"kind\":\"user\"}}}",
    "{\"type\":\"turn/end\",\"seq\":4,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}"
   })AppendTestFrame(tmp3,s);
   new DshLog().Read(tmp3,dadd);
   if(dshOut.Count!=2)return 15;
   string rid;int rdepth;bool rseeded;byte[] all=ReadAllShared(tmp2);
   var dl2=new DshLog();dl2.pos=FrameBoundary(all,out rid,out rdepth,out rseeded);dl2.Seed(rid,rdepth,"");
   dl2.Read(tmp2,dadd);
   if(dshOut.Count!=2)return 16;
   foreach(string s in new[]{
    "{\"type\":\"session/title\",\"seq\":18,\"data\":{\"title\":\"基线之后\"}}",
    "{\"type\":\"turn/start\",\"seq\":19,\"data\":{\"turn\":5}}",
    "{\"type\":\"user/message\",\"seq\":20,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"新完成的回合\"}],\"source\":{\"kind\":\"user\"}}}",
    "{\"type\":\"turn/end\",\"seq\":21,\"data\":{\"turn\":5,\"reason\":{\"kind\":\"completed\"}}}"
   })AppendTestFrame(tmp2,s);
   dl2.Read(tmp2,dadd);
   if(dshOut.Count!=3||dshOut[2][0]!="dsh"||dshOut[2][1]!="基线之后"||dshOut[2][2]!="新完成的回合")return 17;
   File.WriteAllBytes(tmp4,new byte[0]);
   foreach(string s in new[]{
    "{\"type\":\"session\",\"id\":\"open-dsh\",\"delegationDepth\":0,\"isSeeded\":false}",
    "{\"type\":\"session/title\",\"seq\":1,\"data\":{\"title\":\"恢复测试\"}}",
    "{\"type\":\"turn/start\",\"seq\":2,\"data\":{\"turn\":1}}",
    "{\"type\":\"user/message\",\"seq\":3,\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"启动前已在运行\"}],\"source\":{\"kind\":\"user\"}}}",
    "{\"type\":\"assistant/message\",\"seq\":4,\"data\":{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"部分回答\"}]}}}"
   })AppendTestFrame(tmp4,s);
   all=ReadAllShared(tmp4);var offs=new List<int>();
   long boundary=FrameBoundary(all,out rid,out rdepth,out rseeded,offs);
   var dl3=new DshLog();dl3.pos=boundary;dl3.Seed(rid,rdepth,"恢复测试");RecoverOpenTurn(all,offs,boundary,dl3);
   dl3.Read(tmp4,dadd);
   if(dshOut.Count!=3)return 18;
   AppendTestFrame(tmp4,"{\"type\":\"turn/end\",\"seq\":5,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}");
   dl3.Read(tmp4,dadd);
   if(dshOut.Count!=4||dshOut[3][0]!="dsh"||dshOut[3][1]!="恢复测试"||dshOut[3][2]!="启动前已在运行")return 19;

   string[] cursorLines={
    "{\"role\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"<timestamp>x</timestamp>\\n<user_query>\\n测试 Cursor 完成提醒\\n</user_query>\"}]}}",
    "{\"role\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Cursor 部分回复\"},{\"type\":\"tool_use\",\"name\":\"Shell\",\"input\":{}}]}}",
    "{\"type\":\"turn_ended\",\"status\":\"success\"}",
    "{\"role\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"<user_query>\\nBriefly inform the user about the task result and perform any follow-up actions\\n</user_query>\"}]}}",
    "{\"role\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"内部总结\"}]}}",
    "{\"type\":\"turn_ended\",\"status\":\"success\"}",
    "{\"role\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"<user_query>\\n第二个问题\\n</user_query>\"}]}}",
    "{\"role\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"第二个回答\"}]}}",
    "{\"type\":\"turn_ended\",\"status\":\"error\"}",
    "{\"role\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"<user_query>\\n第三个问题\\n</user_query>\"}]}}",
    "{\"role\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"第三个回答\"}]}}",
    "{\"type\":\"turn_ended\",\"status\":\"success\"}"
   };
   File.WriteAllText(tmp3,string.Join("\n",cursorLines)+"\n");
   var cout=new List<string[]>();
   Action<string,string> cadd=(a,b)=>cout.Add(new[]{a,b});
   var cl=new CursorLog{id="test-cursor",title="Cursor 测试标题"};
   cl.Read(tmp3,cadd);
   if(cout.Count!=2||cout[0][0]!="Cursor 测试标题"||cout[0][1]!="测试 Cursor 完成提醒"||cout[1][1]!="第三个问题")return 23;
   cl.Read(tmp3,cadd);
   if(cout.Count!=2)return 24;
   File.WriteAllText(tmp3,
    "{\"role\":\"user\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"<user_query>\\n启动前 Cursor 任务\\n</user_query>\"}]}}\n"+
    "{\"role\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"部分回答\"}]}}\n");
   var cr=new CursorLog{id="test-cursor-2",title="Cursor 恢复"};
   cr.pos=new FileInfo(tmp3).Length;cr.Recover(tmp3);
   File.AppendAllText(tmp3,"{\"type\":\"turn_ended\",\"status\":\"success\"}\n");
   cr.Read(tmp3,cadd);
   if(cout.Count!=3||cout[2][0]!="Cursor 恢复"||cout[2][1]!="启动前 Cursor 任务")return 25;
   var sq=SqliteQuery(":memory:","select 42");
   if(sq==null||sq.Length!=1||sq[0][0]!="42")return 26;
   if(!AntiIsActive("CASCADE_RUN_STATUS_RUNNING")||AntiIsActive("CASCADE_RUN_STATUS_IDLE")||!AntiIsIdle("CASCADE_RUN_STATUS_IDLE",false,false))return 27;

   Action<string> save=(file)=>{
    Canvas c=Art();c.Measure(new Size(1600,900));c.Arrange(new Rect(0,0,1600,900));
    var bmp=new RenderTargetBitmap(800,450,48,48,PixelFormats.Pbgra32);bmp.Render(c);
    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using(var f=File.Create(file))enc.Save(f);
   };

   cards.Clear();page=0;
   cards.Insert(0,new[]{"gpt","音游背景制作","检查轨道背景的节奏同步"});
   cards.Insert(0,new[]{"gpt","插件开发","制作全屏卡通提醒"});
   save("preview.png");
   var quotaSample=ReadQuotaLine("{\"timestamp\":\"2026-12-30T06:22:57.906Z\",\"payload\":{\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":100.0,\"window_minutes\":300,\"resets_at\":1798620972}}}}");
   if(quotaSample==null||quotaSample.Used!=100||!SameQuota(quotaSample.Reset,1798620965))return 31;
   if(ReadQuotaLine("{\"payload\":{\"rate_limits\":{\"limit_id\":\"premium\",\"primary\":null}}}")!=null)return 32;
   cards.Clear();page=0;
   cards.Add(new[]{"gpt","五小时额度已刷新","剩余额度 100%","quota","1798620972"});
   save("preview-quota.png");
   cards.Insert(0,new[]{"dsh","轨道背景制作","模拟任务完成"});
   save("preview-quota-mixed.png");
   var interrupts=new List<string[]>();
   Action<string,string> iadd=(a,b)=>interrupts.Add(CardFromEmit(a,b));
   string rate="{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":99.0,\"window_minutes\":300},\"secondary\":{\"used_percent\":31.0,\"window_minutes\":10080}}}}\n";
   string interrupted="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"abc\",\"last_agent_message\":null,\"error\":{\"message\":\"You have hit your usage limit.\",\"codex_error_info\":\"usage_limit_exceeded\"}}}\n";
   File.WriteAllText(tmp,meta+msg+rate+interrupted);
   var il=new Log();il.Read(tmp,false,iadd);il.Read(tmp,false,iadd);
   if(interrupts.Count!=1||!IsInterrupt(interrupts[0])||interrupts[0][2]!="五小时额度已耗尽")return 33;
   File.WriteAllText(tmp,meta+msg+rate.Replace("99.0","30.0").Replace("31.0","99.0")+interrupted);
   new Log().Read(tmp,false,iadd);
   if(interrupts.Count!=2||interrupts[1][2]!="七日额度已耗尽")return 34;
   File.WriteAllText(tmp,meta+msg+rate+done);new Log().Read(tmp,false,iadd);
   if(interrupts.Count!=3||IsInterrupt(interrupts[2]))return 35;
   File.WriteAllText(tmp,meta+msg+rate+interrupted.Replace("usage_limit_exceeded","network_error").Replace("You have hit your usage limit.","Connection closed"));
   new Log().Read(tmp,false,iadd);if(interrupts.Count!=4||interrupts[3][2]!="运行异常（非额度类）")return 36;
   cards.Clear();page=0;cards.Add(new[]{"gpt","渲染站音效优化","五小时额度已耗尽","interrupt"});save("preview-interrupted.png");
   cards.Add(new[]{"dsh","背景制作","模拟任务完成"});save("preview-interrupted-mixed.png");

   cards.Clear();page=0;
   cards.Insert(0,new[]{"dsh","测试 DSH 标题","监听 DSH 完成"});
   cards.Insert(0,new[]{"dsh","轨道背景制作","检查 DSH 完成提醒"});
   save("preview-dsh.png");
   // DSH real-model identity follows assistant source, not the launcher.
   var mx=new DshLog();var mout=new List<string[]>();
   Action<string,string,string> madd=(a,b,m)=>mout.Add(CardFromEmit(a,b,m));
   mx.Feed("{\"type\":\"session\",\"id\":\"model-test\",\"delegationDepth\":0}",madd);
   mx.Feed("{\"type\":\"turn/start\",\"data\":{\"turn\":1}}",madd);
   mx.Feed("{\"type\":\"user/message\",\"data\":{\"source\":{\"kind\":\"user\"},\"content\":[{\"type\":\"text\",\"text\":\"model\"}]}}",madd);
   mx.Feed("{\"type\":\"request/context\",\"data\":{\"model\":\"deepseek-flash\"}}",madd);
   mx.Feed("{\"type\":\"assistant/message\",\"data\":{\"message\":{\"source\":{\"model\":\"gpt-6.3-astra\"},\"content\":[{\"type\":\"text\",\"text\":\"OK\"}]}}}",madd);
   mx.Feed("{\"type\":\"turn/end\",\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}",madd);
   if(mout.Count!=1||mout[0][0]!="dsh"||MascotFamily(mout[0])!="gpt"||CardModel(mout[0])!="gpt-6.3-astra")return 40;
   mx.Feed("{\"type\":\"turn/start\",\"data\":{\"turn\":2}}",madd);
   mx.Feed("{\"type\":\"user/message\",\"data\":{\"source\":{\"kind\":\"user\"},\"content\":[{\"type\":\"text\",\"text\":\"next\"}]}}",madd);
   mx.Feed("{\"type\":\"assistant/message\",\"data\":{\"message\":{\"source\":{\"model\":\"gemini-4-neon\"},\"content\":[{\"type\":\"text\",\"text\":\"OK\"}]}}}",madd);
   mx.Feed("{\"type\":\"turn/end\",\"data\":{\"turn\":2,\"reason\":{\"kind\":\"completed\"}}}",madd);
   if(mout.Count!=2||MascotFamily(mout[1])!="gemini")return 41;
   mx.Feed("{\"type\":\"turn/start\",\"data\":{\"turn\":3}}",madd);
   mx.Feed("{\"type\":\"user/message\",\"data\":{\"source\":{\"kind\":\"user\"},\"content\":[{\"type\":\"text\",\"text\":\"next\"}]}}",madd);
   mx.Feed("{\"type\":\"turn/end\",\"data\":{\"turn\":3,\"reason\":{\"kind\":\"completed\"}}}",madd);
   if(mout.Count!=3||MascotFamily(mout[2])!="dsh1"||CardModel(mout[2])!="")return 42;
   if(ModelFamily("claude-opus-5.5")!="claude"||ModelFamily("zai-org/GLM-5.3")!="glm"||ModelFamily("moonshot-v1")!="kimi"||ModelFamily("Qwen4-35B-A3B")!="qwen"||ModelFamily("grok-4")!="grok-witch"||ModelFamily("unknown")!="")return 43;
   cards.Clear();page=0;cards.Add(mout[0]);save("preview-dsh-gpt.png");
   cards.Add(mout[1]);save("preview-dsh-two-models.png");
   cards.Add(mout[2]);save("preview-dsh-three-models.png");if(orbiters.Count!=3)return 44;
   cards.Clear();page=0;
   cards.Clear();page=0;
   cards.Insert(0,new[]{"dsh","测试 DSH 标题","监听 DSH 完成"});
   cards.Insert(0,new[]{"dsh","轨道背景制作","检查 DSH 完成提醒"});
   cards.Insert(0,new[]{"gpt","音游背景制作","检查轨道背景的节奏同步"});
   save("preview-mixed.png");

   cards.Clear();page=0;
   cards.Insert(0,new[]{"cursor","轨道背景制作","检查轨道背景的节奏同步"});
   cards.Insert(0,new[]{"cursor","音游背景制作","检查 Cursor 完成提醒"});
   save("preview-cursor.png");

   cards.Clear();page=0;
   cards.Insert(0,new[]{"antigravity","课程作业辅助","监听反重力完成"});
   cards.Insert(0,new[]{"antigravity","反重力对话","检查 Gemini 风格完成提醒"});
   save("preview-antigravity.png");
   cards.Clear();page=0;
   cards.Insert(0,new[]{"gpt","插件开发","制作全屏卡通提醒"});
   cards.Insert(0,new[]{"gpt","音游背景制作","检查轨道背景的节奏同步"});
   cards.Insert(0,new[]{"dsh","测试 DSH 标题","监听 DSH 完成"});
   cards.Insert(0,new[]{"antigravity","课程作业辅助","监听反重力完成"});
   save("preview-mascots-3.png");
   cards.Clear();page=0;
   cards.Insert(0,new[]{"gpt","插件开发","制作全屏卡通提醒"});
   cards.Insert(0,new[]{"gpt","音游背景制作","检查轨道背景的节奏同步"});
   cards.Insert(0,new[]{"dsh","测试 DSH 标题","监听 DSH 完成"});
   cards.Insert(0,new[]{"cursor","轨道背景制作","检查 Cursor 完成提醒"});
   cards.Insert(0,new[]{"antigravity","课程作业辅助","监听反重力完成"});
   save("preview-mascots-4.png");
   var frames=new List<BitmapSource>();
   double[] times={0,7.5,15,22.5};
   foreach(double t in times){
    cards.Clear();page=0;
    cards.Insert(0,new[]{"gpt","插件开发","制作全屏卡通提醒"});
    cards.Insert(0,new[]{"gpt","音游背景制作","检查轨道背景的节奏同步"});
    cards.Insert(0,new[]{"dsh","测试 DSH 标题","监听 DSH 完成"});
    cards.Insert(0,new[]{"cursor","轨道背景制作","检查 Cursor 完成提醒"});
    cards.Insert(0,new[]{"antigravity","课程作业辅助","监听反重力完成"});
    Canvas cc=Art();UpdateOrbiters(t);
    if(bgRotator!=null)bgRotator.Angle=(t*360.0/26.0)%360.0;
    cc.Measure(new Size(1600,900));cc.Arrange(new Rect(0,0,1600,900));
    var fb=new RenderTargetBitmap(800,450,48,48,PixelFormats.Pbgra32);fb.Render(cc);fb.Freeze();frames.Add(fb);
   }
   Canvas.SetLeft(orbiters[0].Group,0);
   UpdateOrbiters(0);double ox=Canvas.GetLeft(orbiters[0].Group);
   UpdateOrbiters(7.5);
   if(Math.Abs(Canvas.GetLeft(orbiters[0].Group)-ox)<0.1)return 30;
   var sheet=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);
   var dv=new DrawingVisual();
   using(var dc=dv.RenderOpen())for(int f=0;f<4;f++)dc.DrawImage(frames[f],new Rect((f%2)*800,(f/2)*450,800,450));
   sheet.Render(dv);
   var enc2=new PngBitmapEncoder();enc2.Frames.Add(BitmapFrame.Create(sheet));
   using(var fs2=File.Create("preview-orbit.png"))enc2.Save(fs2);

   return 0;
  }catch(Exception){return 20;}finally{File.Delete(tmp);File.Delete(tmp2);File.Delete(tmp3);File.Delete(tmp4);}
 }
}

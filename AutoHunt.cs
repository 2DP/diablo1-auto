using System;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Drawing;
using System.Media;
using System.Windows.Forms;

partial class Hunt {
 const int ToggleKey=0x58, End=35, Esc=27;
 [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int rights,bool inherit,int id);
 [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h,IntPtr a,byte[] b,int n,out IntPtr got);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
 [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr w,out int pid);
 [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 static bool Key(int k){return GetAsyncKeyState(k)<0;}
 static int Foreground(){int pid;GetWindowThreadProcessId(GetForegroundWindow(),out pid);return pid;}
 static readonly Stopwatch clock=Stopwatch.StartNew();
 static long Now{get{return clock.ElapsedMilliseconds;}}
 static volatile bool active,quit;
 static bool held,diagnostic;
 static volatile string note="던전에서 X를 눌러 시작하세요.";
 static volatile Options prefs=new Options();
 static int pid,delta,player,map,level,view,world,w,h,tx,ty,cx,cy,grid,mw,mh;
 static int scene,zone,input;
 static long manualUntil;
 const string TravelNote="지역 이동으로 정지했습니다. 던전에서 X로 다시 시작하세요.";
 sealed class TravelStop:Exception {
  public TravelStop(string message=TravelNote):base(message){}
 }
 static byte[] solidity;
 static IntPtr proc,window;
 static Dictionary<int,long> skip=new Dictionary<int,long>();
 static int last,attempts,miss,fail;
 static Target opening;
 static long openingUntil;
 // Three overlapping plucked notes with a soft attack and a short tail.
 static byte[] Chime(bool on){
  const int rate=44100,frames=rate*62/100;
  double[] notes=on?new[]{392.00,493.88,659.26}:new[]{587.33,440.00,293.66};
  using(var ms=new MemoryStream())
  using(var writer=new BinaryWriter(ms)){
   writer.Write(0x46464952);writer.Write(36+frames*2);writer.Write(0x45564157);
   writer.Write(0x20746d66);writer.Write(16);writer.Write((short)1);writer.Write((short)1);
   writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);
   writer.Write(0x61746164);writer.Write(frames*2);
   for(int i=0;i<frames;i++){
    double sample=0;
    for(int k=0;k<notes.Length;k++){
     double t=i/(double)rate-k*0.093;
     if(t<=0)continue;
     double phase=2*Math.PI*notes[k]*t;
     double env=(1-Math.Exp(-170*t))*Math.Exp(-9*t);
     sample+=env*(Math.Sin(phase)+0.22*Math.Sin(2.002*phase)*Math.Exp(-11*t)
                  +0.09*Math.Sin(3.01*phase)*Math.Exp(-16*t));
    }
    writer.Write((short)(sample*6900*Math.Min(1,(frames-1-i)/(rate*0.06))));
   }
   return ms.ToArray();
  }
 }
 static SoundPlayer up,downSound;
 static void PlayStatus(bool on){
  try{
   if(up==null)up=new SoundPlayer(new MemoryStream(Chime(true)));
   if(downSound==null)downSound=new SoundPlayer(new MemoryStream(Chime(false)));
   var sound=on?up:downSound;
   sound.Load();sound.Play();
  }catch(Exception ex){Console.WriteLine("알림음 재생 실패  "+ex.Message);}
 }
 static bool TogglePressed(){
  bool down=Key(ToggleKey),edge=down&&!held;held=down;
  return edge&&!Key(17)&&!Key(18)&&!Key(91)&&!Key(92);
 }
 static void Status(bool on,string reason){
  bool changed=active!=on;
  ResetRoute();
  active=on;last=attempts=miss=fail=0;skip.Clear();opening=null;
  idleSince=busySince=retryAfter=manualUntil=0;recoveries=0;rightTurn=false;
  sentSkill=null;unconfirmed=0;nextInterrupt=0;
  nextDrink=nextRefill=0;lastLow=double.PositiveInfinity;
  chase=new Pursuit();fled.Clear();dangerUntil=nextSample=0;lifeLevel=-1;
  Array.Clear(locked,0,locked.Length);routeOwner=0;
  string s=(on?"ON  ":"OFF  ")+reason;
  note=reason;
  Console.WriteLine(DateTime.Now.ToString("HH:mm:ss")+"  "+s);
  if(changed&&prefs.Sound)PlayStatus(on);
 }
 static bool Running(){
  if(Key(End)) quit=true;
  bool edge=TogglePressed();
  if(active && (quit||edge||Key(Esc)||Key(9)||Key(73)||Key(67)||Key(66)||Key(13)||GetForegroundWindow()!=window||Foreground()!=pid)){
   Status(false,"정지");return false;
  }
  return active;
 }
 static void Valid(bool ok){if(!ok)throw new InvalidOperationException("게임 상태가 바뀌었거나 읽을 수 없습니다.");}
 static byte[] Read(int a,int n){
  IntPtr got;byte[] b=new byte[n];
  Valid(a>65535 && ReadProcessMemory(proc,new IntPtr(a),b,n,out got) && got.ToInt64()==n);return b;
 }
 static int I(byte[] b,int p){return BitConverter.ToInt32(b,p);}
 static int R(int a){return I(Read(a,4),0);}
 static int G(int a){return R(delta+a);}
 static int X(int pos){return pos&65535;}
 static int Y(int pos){return (int)((uint)pos>>16);}
 static bool SupportedFile(string file){
  if(string.IsNullOrEmpty(file)||!Path.IsPathFullyQualified(file)||!File.Exists(file))return false;
  string name=Path.GetFileName(file);
  if(!string.Equals(name,"Belzebub.exe",StringComparison.OrdinalIgnoreCase)&&
     !string.Equals(name,"Belzebub-ChainFix.exe",StringComparison.OrdinalIgnoreCase))return false;
  using(var sha=SHA256.Create())using(var stream=File.OpenRead(file)){
   string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
   return hash=="EFB5BB85624FDFFF8FA0C8BC9668A770165BB3730D55A7016CD35195F8AED2A0" ||
    hash=="29A3397CE83513BFC0EDC6938FE0EA665662477902C48C0F9D68D2BC45EC027B";
  }
 }
 static bool SameInstall(string file,string selected){
  return !string.IsNullOrEmpty(selected)&&Path.IsPathFullyQualified(selected)&&
   string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)),Path.GetDirectoryName(Path.GetFullPath(selected)),StringComparison.OrdinalIgnoreCase);
 }
 static bool Available(string file){
  try{return SupportedFile(file);}catch{return false;}
 }
 static string FindGame(){
  foreach(string name in new[]{"Belzebub","Belzebub-ChainFix"}){
   string beside=Path.Combine(AppContext.BaseDirectory,name+".exe");
   if(Available(beside))return beside;
   foreach(var p in Process.GetProcessesByName(name))using(p){
    try{string path=p.MainModule.FileName;if(Available(path))return path;}catch{}
   }
  }
  return "";
 }
 // The scene enters phase 3 before unloading the old level. The player
 // and queue pointers may still look valid during that interval.
 static bool Playable(byte[] state,int floor,int hero,int area){
  // 2 = playing, 0x22 = no destination queued for a level change.
  return I(state,0)==2&&floor>0&&I(state,8)==floor&&hero>65535&&area>65535&&
   I(state,12)==hero&&I(state,16)==area&&I(state,36)==0x22;
 }
 static bool Ready(){
  if(scene<=65535||G(0x6bbc98)!=scene||!Playable(Read(scene+0x4c,40),zone,player,world))return false;
  return input>65535&&G(0x6bbca0)==input&&R(input+4)==world&&Read(input+0xae,1)[0]==1&&
   (Read(world+0x118,1)[0]&3)==2&&R(world+24)==player&&R(world+188)!=0&&
   G(0x6bbd18)==player&&R(player+36)==level&&R(player+28)==map&&R(player+32)==world&&
   R(map)==grid&&G(0x6bbd74)==view&&R(player+0x158)!=0;
 }
 static void RequirePlay(){
  if(!diagnostic&&!Ready())throw new TravelStop();
 }
 static bool CanSend(bool interruptWalk=false){
  if(diagnostic||!Running()||!Free())return false;
  RequirePlay();
  if((interruptWalk?!AutoWalking():Busy())||R(player+0x158)!=(tx|(ty<<16)))return false;
  if(!Playable(Read(scene+0x4c,40),zone,player,world))throw new TravelStop();
  return true;
 }
 static void EndTravel(string reason){
  Status(false,reason);
  walked.Clear();gates.Clear();barrels.Clear();mapKey=0;
  if(proc!=IntPtr.Zero){CloseHandle(proc);proc=IntPtr.Zero;}
  scene=input=zone=player=world=level=map=grid=view=0;
 }
 static void Attach(Process p){
  string path=p.MainModule.FileName;
  if(!diagnostic&&!SameInstall(path,prefs.GameFile))throw new Exception("게임 위치 탭에서 실행 중인 게임 파일을 지정하세요.");
  if(!SupportedFile(path))throw new Exception("지원하는 Belzebub.exe 또는 Belzebub-ChainFix.exe를 선택하세요.");
  if(proc!=IntPtr.Zero)CloseHandle(proc);
  pid=p.Id;delta=p.MainModule.BaseAddress.ToInt32()-0x400000;proc=OpenProcess(diagnostic?0x10:0x38,false,pid);
  if(proc==IntPtr.Zero)throw new Exception("게임과 같은 권한으로 실행하세요.");
  hpModule=prefs.AutoHeal?p.Modules.Cast<ProcessModule>().FirstOrDefault(m=>string.Equals(m.ModuleName,"mvar.dll",StringComparison.OrdinalIgnoreCase))?.BaseAddress.ToInt32()??0:0;
  if(prefs.AutoHeal&&hpModule==0)throw new Exception("HP를 확인할 수 없습니다.");
  scene=G(0x6bbc98);input=G(0x6bbca0);
  if(scene<=65535)throw new TravelStop();
  var state=Read(scene+0x4c,40);
  zone=I(state,8);player=G(0x6bbd18);world=I(state,16);
  if(!diagnostic&&!Playable(state,zone,player,world)){
   if(I(state,0)==5)throw new TravelStop("일시 정지를 해제하고 X를 눌러 주세요.");
   throw new TravelStop(zone==0?"마을에서는 대기합니다. 던전에서 X를 눌러 주세요.":TravelNote);
  }
  Valid(player>65535&&world==R(player+32));
  map=R(player+28);level=R(player+36);
  view=R(player+24);grid=R(map);
  int size=R(map+4);mw=X(size);mh=Y(size);
  Valid(mw>=8&&mw<=512&&mh>=8&&mh<=512);
  int sol=R(map+24),count=R(sol+8);
  Valid(count>0&&count<65536&&Read(sol+12,1)[0]!=0);
  solidity=Read(R(sol+4),count);
  Refresh();
  exits=new bool[mw*mh];
  var columns=Read(grid,4*mw);
  for(int x=0;x<mw;x++){
   var col=Read(I(columns,x*4),56*mh);
   for(int y=0;y<mh;y++)if((I(col,56*y+24)&0x800)!=0)
    MarkExit(exits,mw,mh,x,y);
  }
  RequirePlay();
 }
 // Keep one tile of clearance around the level's transition footprints.
 static bool[] exits=Array.Empty<bool>();
 static void MarkExit(bool[] mask,int width,int height,int x,int y){
  for(int u=Math.Max(0,x-1);u<=Math.Min(width-1,x+1);u++)
   for(int v=Math.Max(0,y-1);v<=Math.Min(height-1,y+1);v++)mask[u*height+v]=true;
 }
 static bool ExitZone(int x,int y)=>exits[x*mh+y];
 static void Refresh(){
  RequirePlay();
  Valid(player==G(0x6bbd18)&&level==R(player+36)&&world==R(player+32)&&map==R(player+28)&&grid==R(map)&&R(level+12)==player&&R(level)==world&&R(level+4)==map&&view==G(0x6bbd74));
  byte[] v=Read(view,48);w=I(v,0);h=I(v,4);cx=I(v,40);cy=I(v,44);
  int pos=R(player+0x158);tx=X(pos);ty=Y(pos);
  Valid(tx>0&&tx<mw&&ty>0&&ty<mh&&w>=640&&h>=400);
 }
 static bool Clear(int x,int y){
  if(x<1||y<1||x>=mw||y>=mh||ExitZone(x,y))return false;
  byte[] t=Read(R(grid+4*x)+56*y,36);
  return X(I(t,0))==x&&Y(I(t,0))==y&&FloorTile(t,0);
 }
 // Tile coordinates use the game's isometric axes. The automap stores one
 // discovery bit per 2x2 group, at the even/even coordinate.
 class Routes {
  public readonly int width,height;
  public bool[] floor,seen,wall;
  public Target[] doors;
  public int[] prev;
  public long[] dist;
  public int start;
  public Routes(int w,int h){
   width=w;height=h;floor=new bool[w*h];seen=new bool[w*h];doors=new Target[w*h];
   prev=new int[w*h];dist=new long[w*h];wall=new bool[w*h];
  }
  public int At(int x,int y){return x*height+y;}
  public int U(int key){return key/height;}
  public int V(int key){return key%height;}
  public bool Inside(int x,int y){return x>0&&y>0&&x<width-1&&y<height-1;}
  public bool FreeAt(int x,int y){return Inside(x,y)&&floor[At(x,y)];}
  public void Search(int x,int y,bool minimizeBarrels=false){
   expanded=null;
   start=At(x,y);
   for(int i=0;i<prev.Length;i++)prev[i]=-1;
   var q=new Queue<int>();
   var weighted=minimizeBarrels?new PriorityQueue<int,long>():null;
   if(minimizeBarrels)weighted.Enqueue(start,0);else q.Enqueue(start);
   prev[start]=start;dist[start]=0;
   while(minimizeBarrels?weighted.Count>0:q.Count>0){
    int a=minimizeBarrels?weighted.Dequeue():q.Dequeue(),u=U(a),v=V(a);
    for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++){
     int i=u+dx,j=v+dy;if(!Inside(i,j))continue;
     int b=At(i,j);
     if(prev[b]>=0||(!floor[b]&&doors[b]==null))continue;
     if(dx!=0&&dy!=0&&(!FreeAt(i,v)||!FreeAt(u,j)||doors[a]!=null||doors[b]!=null))continue;
     // Entry cost depends only on the destination. The first popped
     // predecessor therefore gives the cheapest way into this cell.
     prev[b]=a;dist[b]=dist[a]+1;
     if(minimizeBarrels){
      if(doors[b]?.name=="배럴")dist[b]+=floor.Length;
      weighted.Enqueue(b,dist[b]);
     }else q.Enqueue(b);
    }
   }
  }
  public int Nearest(Func<int,bool> match){
   int best=-1;
   for(int a=0;a<prev.Length;a++)if(a!=start&&prev[a]>=0&&
     (best<0||dist[a]<dist[best])&&match(a))best=a;
   return best;
  }
  public int Explore(){
   int goal=Nearest(a=>floor[a]&&!seen[a]);
   return goal>=0?goal:Nearest(a=>doors[a]?.name=="문");
  }
  Routes expanded;
  public Routes WithBarrels(){
   if(expanded!=null)return expanded;
   var r=new Routes(width,height){floor=floor,seen=seen,wall=wall,doors=(Target[])doors.Clone()};
   foreach(var b in barrels){
    int a=At(b.x,b.y);
    if(!floor[a]&&!wall[a]&&doors[a]==null&&skip.GetValueOrDefault(b.id)<=Now&&avoid.GetValueOrDefault(a)<=Now)
     r.doors[a]=b;
   }
   r.Search(U(start),V(start),true);
   return expanded=r;
  }
  public int Approach(Target t){
   int best=-1;
   for(int x=t.x-1;x<=t.x+1;x++)for(int y=t.y-1;y<=t.y+1;y++){
    if(!Inside(x,y))continue;
    int a=At(x,y);
    if(doors[a]!=null&&x!=t.x&&y!=t.y)continue;
    if(a==start||(x==t.x&&y==t.y)||(!floor[a]&&doors[a]==null)||prev[a]<0||!Line(x,y,t.x,t.y,FreeAt))continue;
    if(best<0||dist[a]<dist[best])best=a;
   }
   return best;
  }
  public List<int> Path(int goal){
   var route=new List<int>();
   if(goal>=0&&prev[goal]>=0)
    for(int a=goal;a!=start;a=prev[a])route.Add(a);
   route.Reverse();return route;
  }
 }
 static HashSet<int> walked=new HashSet<int>();
 static Dictionary<int,long> avoid=new Dictionary<int,long>();
 static List<Target> gates=new List<Target>();
 static List<Target> barrels=new List<Target>();
 static Target[] locked=new Target[4];
 static int routeOwner;
 static int mapKey,waypoint=-1,progressAt=-1,stalls,destination=-1;
 static bool exploring;
 static long lastProgress,restUntil;
 static void ResetRoute(){
  if(mapKey!=grid){mapKey=grid;walked.Clear();}
  avoid.Clear();waypoint=-1;progressAt=-1;stalls=0;restUntil=0;destination=-1;
 }
 static bool FloorTile(byte[] b,int off){
  int tile=X(I(b,off+20)),flags=I(b,off+24),unit=I(b,off+32);
  return tile<solidity.Length&&(solidity[tile]&1)==0&&(flags&0x800)==0&&
   ((unit==0&&(flags&3)==0)||unit==player+12);
 }
 static Routes Dungeon(){
  var r=new Routes(mw,mh);
  var columns=Read(grid,4*mw);
  for(int i=0;i<mw;i++){
   var col=Read(I(columns,4*i),mh*56);
   for(int j=0;j<mh;j++){
    int a=r.At(i,j),off=j*56;
    Valid(I(col,off)==(i|(j<<16)));
    if(exits[a]){r.wall[a]=true;continue;}
    r.floor[a]=FloorTile(col,off);
    int tile=X(I(col,off+20));
    r.wall[a]=tile>=solidity.Length||(solidity[tile]&1)!=0;
    if((i&1)==0&&(j&1)==0&&(I(col,off+24)&512)!=0)
     for(int dx=0;dx<2&&i+dx<mw;dx++)for(int dy=0;dy<2&&j+dy<mh;dy++)r.seen[r.At(i+dx,j+dy)]=true;
   }
  }
  foreach(int a in walked)r.seen[a]=true;
  foreach(var t in gates){
   int a=r.At(t.x,t.y);r.floor[a]=false;
   if(exits[a])continue;
   if((!skip.ContainsKey(t.id)||skip[t.id]<=Now)&&prefs.Door)r.doors[a]=t;
  }
  foreach(var pair in avoid)if(pair.Value>Now){r.floor[pair.Key]=false;r.doors[pair.Key]=null;}
  r.Search(tx,ty);return r;
 }
 static Target Ground(int x,int y){
  if(!Clear(x,y)||!Line(tx,ty,x,y,Clear))return null;
  var cell=Read(R(grid+4*x)+56*y,12);
  int sx=I(cell,4)+32-cx,sy=I(cell,8)+16-cy;
  if(sx<32||sy<48||sx>=w-32||sy>=h-145)return null;
  return new Target{type=0,id=-1-x*mh-y,x=x,y=y,sx=sx,sy=sy,name="탐색 이동"};
 }
 static bool ArrivedElsewhere(int here,int from,int goal)=>goal>=0&&from>=0&&here!=from&&here!=goal;
 static Target Navigate(Target owner=null,Routes plan=null){
  int ownerId=owner==null?0:owner.id;
  if(routeOwner!=ownerId){
   routeOwner=ownerId;waypoint=destination=-1;restUntil=0;
  }
  int here=tx*mh+ty;
  if(waypoint>=0){
   if(here!=progressAt){progressAt=here;lastProgress=Now;stalls=0;}
   if(here!=waypoint){
    if(Now-lastProgress<1050)return null;
    avoid[waypoint]=Now+9000;stalls++;
   }
   waypoint=-1;
  }
  if(Now<restUntil)return null;
  var r=plan??Dungeon();
  int goal=owner==null?destination:owner.approach;
  exploring=owner==null;
  if(goal==here||goal<0||r.prev[goal]<0||(exploring&&r.seen[goal]&&r.doors[goal]==null))goal=-1;
  if(owner!=null&&goal<0)return null;
  if(goal<0&&prefs.Explore){goal=r.Explore();exploring=true;}
  if(goal<0&&exploring&&prefs.Explore&&barrels.Count>0){
   r=r.WithBarrels();
   goal=r.Nearest(a=>r.floor[a]&&!r.seen[a]);
  }
  destination=goal;
  if(goal<0){restUntil=Now+1000;return null;}
  var path=r.Path(goal);
  if(diagnostic)Console.WriteLine("경로 ({0},{1}) -> ({2},{3})  {4}칸 / 문 {5}",tx,ty,r.U(goal),r.V(goal),path.Count,path.Count(a=>r.doors[a]!=null));
  int n=0;
  while(n<path.Count&&n<1&&r.doors[path[n]]==null)n++;
  if(n==0)return r.doors[path[0]];
  for(int i=n-1;i>=0;i--){
   int a=path[i];
   if(!Line(tx,ty,r.U(a),r.V(a),r.FreeAt))continue;
   var step=Ground(r.U(a),r.V(a));
   if(step!=null)return step;
  }
  avoid[path[0]]=Now+5000;restUntil=Now+150;return null;
 }
 static void RouteTests(){
  var r=new Routes(11,11);
  for(int x=1;x<10;x++)for(int y=1;y<10;y++){
   int a=r.At(x,y);r.floor[a]=x!=5||y==8;r.seen[a]=true;
  }
  int goal=r.At(7,2),gap=r.At(5,8);
  r.seen[goal]=false;r.Search(3,2);
  Valid(r.Explore()==goal&&r.Path(goal).Contains(gap));
  Valid(r.Path(r.Approach(new Target{x=7,y=2})).Contains(gap));
  r.floor[gap]=false;r.Search(3,2);Valid(r.Explore()==-1);
  r.doors[gap]=new Target{type=4,name="문"};r.Search(3,2);
  Valid(r.Explore()==goal&&r.Path(goal).Contains(gap));
  r.Search(4,8);Valid(r.Path(goal)[0]==gap);
  r.doors[gap]=null;r.floor[gap]=true;r.seen[goal]=true;r.Search(4,8);Valid(r.Explore()==-1);
  r.floor[r.At(1,2)]=r.floor[r.At(2,1)]=false;r.Search(1,1);
  Valid(r.Path(r.At(2,2)).Count==0);
  Console.WriteLine("Exploration, detour, door, unreachable and corner tests passed.");
 }
 // Traverse just the line segment. At a corner test both adjacent cells.
 static bool Line(int x,int y,int u,int v,Func<int,int,bool> clear){
  int dx=Math.Abs(u-x),dy=Math.Abs(v-y),sx=Math.Sign(u-x),sy=Math.Sign(v-y);
  for(int i=0,j=0;i<dx||j<dy;){
   int d=(2*i+1)*dy-(2*j+1)*dx;
   if(d==0&&(!clear(x+sx,y)||!clear(x,y+sy)))return false;
   if(d<=0){x+=sx;i++;}if(d>=0){y+=sy;j++;}
   if((x!=u||y!=v)&&!clear(x,y))return false;
  }
  return true;
 }
 // In this build +0x88 stores the pile amount or the scroll's spell index.
 static string Loot(int vt,int item,int value){
  switch(vt){
   case 0x636a70:return prefs.Gold&&value>=prefs.Minimum?"골드":null;
   case 0x636f00:
    return item>=0&&item<=6&&item!=3&&prefs.Potion[item]?PotionNames[item]:null;
   case 0x636710:return prefs.BookOn&&(prefs.AllBooks||(value>=0&&value<64&&prefs.Book[value]))?"마법책":null;
   case 0x637258:return prefs.ScrollOn&&(prefs.AllScrolls||(value>=0&&value<64&&prefs.Scroll[value]))?(value==11?"타운포탈 스크롤":"스크롤"):null;
   case 0x6365d8:return prefs.Normal?"일반":null;
   case 0x636cb0:return prefs.Magic?"매직":null;
   case 0x637380:return prefs.SetGear?"세트":null;
   case 0x636828:return prefs.Crafted?"제작":null;
   case 0x637010:return prefs.Rare?"레어":null;
   case 0x63ca78:return prefs.Unique?"유니크":null;
   default:return null;
  }
 }
 static string Openable(int vt,int kind,int state){
  if(vt==0x643e20&&prefs.BreakBarrels&&state==0&&(kind==4||(kind==5&&prefs.Explosive)))return "배럴";
  // The door's name table distinguishes closed from open, blocked and locked.
  if(vt==0x644540)return prefs.Door&&(state==1||state==3||state==4)?"문":null;
  if(vt!=0x644348||(state!=0&&state!=2&&state!=3))return null;
  if(kind==6||kind==12)return prefs.Shelf?"책장":null;
  if(kind>=18&&kind<=20)return prefs.Chest[kind-18]?"상자":null;
  return null;
 }
 class Target{
  public int ptr,id,type,x,y,sx,sy;
  public bool detour,blockedNear;
  public int approach=-1,steps=-1;
  public bool viaBarrel,viaDoor;
  public int Distance(int px,int py)=>steps>=0?steps:Gap(px,py,x,y);
  public int Priority {get{
   if(type==7)return 0;
   if(type==4)return name=="문"?3:1;
   return 2;
  }}
  public bool Same(Target t){return t!=null&&id==t.id&&ptr==t.ptr&&type==t.type&&(type==0||name==t.name);}
  public string name;
 }
 static bool WithinLootRange(int type,int distance)=>type!=5||distance<=15;
 static Target Check(int ptr,int expected,bool scanning=false){
  bool mob=expected==7,obj=expected==4;
  byte[] a=Read(ptr,mob?228:obj?108:0x8c);
  int tag=mob?208:obj?32:20;
  int type=I(a,tag),id=I(a,tag+4);
  if(type!=expected||id<=0)return null;
  if(obj&&(I(a,12)!=map||I(a,16)!=world))return null;
  string name=mob?"몬스터":obj?Openable(I(a,0)-delta,I(a,24),I(a,104)):Loot(I(a,0)-delta,I(a,12),I(a,0x88));
  if(name==null)return null;
  if(mob&&((I(a,224)&5)!=4||I(a,148)==2||I(a,20)!=map||I(a,24)!=world))return null;
  int pos=I(a,mob?56:obj?28:16),x=X(pos),y=Y(pos);
  int pixel=mob?84:obj?48:88;
  int sx=I(a,pixel)-cx,sy=I(a,pixel+4)-cy;
  if(x<=0||y<=0||x>=mw||y>=mh||ExitZone(x,y))return null;
  var target=new Target{ptr=ptr,id=id,type=type,x=x,y=y,sx=sx,sy=sy,name=name};
  if(scanning&&name=="문")gates.Add(target);
  if(name=="배럴"){
   if((I(a,44)&1)==0)return null;
   if(scanning){barrels.Add(target);return null;}
   if(Clear(x,y))return null;
  }
  bool outside=sx<10||sx>=w-10||sy<14||sy>=h-95;
  if(outside&&!(scanning&&!mob&&target.Same(locked[target.Priority])))return null;
  int d=Math.Max(Math.Abs(tx-x),Math.Abs(ty-y));
  if(!WithinLootRange(type,d)||d>Math.Min(72,w/32+h/32))return null;
  int range=mob?prefs.Range:1;
  bool blocked=(d<=range||(mob&&d<=2))&&!Line(tx,ty,x,y,Clear);
  target.detour=outside||d>range||blocked||(type==5&&!Clear(x,y));
  target.blockedNear=blocked;
  if(target.detour&&!scanning)return null;
  return target;
 }
 // All candidates in one scan share a single flood fill. The cost of
 // breaking barrels influences path choice but never counts as extra tiles.
 static List<Target> MeasureTargets(List<Target> raw,ref Routes plan){
  var reachable=new List<Target>(raw.Count);
  foreach(var t in raw){
   t.viaBarrel=t.viaDoor=false;t.approach=-1;t.steps=-1;
   if(t.detour){
    plan??=Dungeon();
    var r=plan;
    if(t.type==5&&!r.FreeAt(t.x,t.y))continue;
    if(!prefs.Detour&&!Line(r.U(r.start),r.V(r.start),t.x,t.y,r.FreeAt))continue;
    int a=r.Approach(t);
    if(a<0&&barrels.Count>0){
     r=plan.WithBarrels();a=r.Approach(t);t.viaBarrel=true;
    }
    if(a<0)continue;
    t.approach=a;
    // Include the last tile occupied by the monster or drop.
    t.steps=1;
    for(int k=a;k!=r.start;k=r.prev[k]){
     t.steps++;
     if(r.doors[k]!=null)t.viaDoor=true;
    }
    if(!WithinLootRange(t.type,t.steps))continue;
   }
   reachable.Add(t);
  }
  return Rank(reachable,tx,ty);
 }
 static bool NearbyEnemy(List<Target> candidates)=>candidates.Any(t=>t.type==7&&t.Distance(tx,ty)<=prefs.SafeDistance);
 static int Squared(Target t,int x,int y)=>(t.x-x)*(t.x-x)+(t.y-y)*(t.y-y);
 static List<Target> Rank(IEnumerable<Target> targets,int px,int py){
  return targets.OrderBy(t=>t.Priority)
   .ThenBy(t=>t.type==7&&(t.detour||t.blockedNear)?1:0)
   .ThenBy(t=>t.type==7?t.Distance(px,py):0)
   .ThenBy(t=>t.type==7?Squared(t,px,py):0)
   .ThenBy(t=>t.Same(locked[t.Priority])?0:1)
   .ThenBy(t=>t.Distance(px,py))
   .ThenBy(t=>Squared(t,px,py))
   .ThenBy(t=>t.id).ToList();
 }
 // Only reachable candidates remain. Keep the selected route for movement.
 static Target ClosestMob(List<Target> candidates,ref Routes plan){
  if(candidates.Count==0||candidates[0].type!=7)return null;
  Target best=candidates[0];
  if(prefs.ChaseFirst&&locked[0]!=null)
   best=candidates.Find(m=>m.Same(locked[0]))??best;
  else if(!prefs.ChaseFirst&&unconfirmed>=3&&Adjacent(sentSkill))
   best=candidates.Find(m=>Adjacent(m)&&!m.Same(sentSkill))??best;
  if(best.viaBarrel)plan=plan.WithBarrels();
  return best;
 }
 static Target LocalPickup(List<Target> candidates,ref Routes plan,long now){
  if(now<dangerUntil||NearbyEnemy(candidates))return null;
  // Finish an existing chest route. Otherwise collect nearby drops before
  // leaving for a distant chest even when there are no monsters on screen.
  bool keepChest=locked[1]!=null&&candidates.Any(t=>t.Same(locked[1]));
  foreach(var t in candidates){
   if(t.Priority!=1&&t.Priority!=2)continue;
   if(keepChest&&!t.Same(locked[1]))continue;
   if(t.Distance(tx,ty)>prefs.PickupRadius||t.viaDoor||t.viaBarrel)continue;
   return t;
  }
  return null;
 }
 static Target SelectTarget(List<Target> candidates,ref Routes plan){
  if(locked[2]!=null&&!candidates.Any(Adjacent)&&!candidates.Any(t=>t.Same(locked[2]))){
   if(routeOwner==locked[2].id)ResetLeg();
   locked[2]=null;
  }
  // Discard a dead/vanished monster before resuming a suspended route.
  if(locked[0]!=null&&!candidates.Any(c=>c.Same(locked[0]))){
   locked[0]=null;
   ResetLeg();
  }
  var nearby=LocalPickup(candidates,ref plan,Now);
  if(nearby!=null){locked[nearby.Priority]=nearby;return nearby;}
  var mob=ClosestMob(candidates,ref plan);
  if(mob!=null){
   if(!mob.Same(locked[0]))ResetLeg();
   locked[0]=mob;
   return mob;
  }
  foreach(var t in candidates){
   if(t.type==7)continue;
   if(t.viaBarrel)plan=plan.WithBarrels();
   locked[t.Priority]=t;
   return t;
  }
  return null;
 }
 static List<Target> Scan(){
  Refresh();var targets=new List<Target>();
  gates.Clear();barrels.Clear();walked.Add(tx*mh+ty);
  foreach(int off in new[]{112,244,20}){
   int count=R(level+off+8);Valid(count>=0&&count<=4096);
   if(count==0)continue;
   byte[] ptrs=Read(R(level+off),count*4);
   for(int i=0;i<count;i++){
    int p=I(ptrs,i*4);if(p==0)continue;
    Target t=Check(p,off==112?7:off==244?5:4,true);
    if(t!=null&&(!skip.ContainsKey(t.id)||skip[t.id]<Now))targets.Add(t);
   }
  }
  nearMobs=targets.Count(Adjacent);
  screenMobs=targets.Count(t=>t.type==7);
  return targets;
 }
 static bool Free(){
  // Leave a manual portal click and its initial movement to the game.
  if(Key(1)||Key(2)){manualUntil=Now+900;return false;}
  return Now>=manualUntil&&!Key(16)&&!Key(17)&&!Key(18);
 }
 // The game consumes one 56-byte value per step. Only reuse an existing
 // empty slot. Never allocate in the game or change its pointer table.
 [DllImport("kernel32.dll")] static extern bool WriteProcessMemory(IntPtr h,IntPtr address,byte[] data,int count,out IntPtr written);
 static void Put(int address,byte[] value){
  if(R(scene+0x4c)!=2)throw new TravelStop();
  IntPtr count;
  Valid(!diagnostic&&active&&WriteProcessMemory(proc,new IntPtr(address),value,value.Length,out count)&&count.ToInt64()==value.Length);
 }
 static byte[] ActionData(Target t,int detail,int flags,int skill=31,bool ranged=false){
  var words=new int[14];
  words[0]=t.type;words[1]=t.type==0?-1:t.id;words[2]=detail;words[3]=flags&65535;
  words[4]=t.x|(t.y<<16);
  bool attack=t.type==7||t.name=="배럴";
  words[5]=t.type==0?1:attack?4:2;
  if(attack)words[7]=skill;
  if(t.type==7&&ranged)words[5]=8;
  var bytes=new byte[56];Buffer.BlockCopy(words,0,bytes,0,56);return bytes;
 }
 static bool QueueCapacity(int cap){
  if(cap>=8&&cap<=1024&&(cap&(cap-1))==0)return true;
  // The game grows its deque by max(8, capacity / 2), including 24 and 36.
  for(int n=8;n<=1024;n+=Math.Max(8,n/2))if(n==cap)return true;
  return false;
 }
 static bool IsVacant(byte[] header){
  int cap=I(header,4);
  return I(header,0)>65535&&QueueCapacity(cap)&&I(header,8)==0&&I(header,12)==0;
 }
 static bool IdleSlot(out int slot,out int index,out int table){
  slot=index=table=0;
  var head=Read(player+0x198,16);
  if(!IsVacant(head))return false;
  table=I(head,0);var pointers=Read(table,I(head,4)*4);
  for(int i=0;i<pointers.Length;i+=4){
   int address=I(pointers,i);
   if(address<65536||(address&3)!=0)continue;
   var previous=Read(address,56);
   int kind=I(previous,20);
   if(kind!=1&&kind!=2&&kind!=4&&kind!=8&&kind!=16&&kind!=32&&kind!=64)continue;
   slot=address;index=i/4;return true;
  }
  return false;
 }
 static bool Released(byte[] header){
  return I(header,0)==0&&I(header,4)==0&&I(header,8)==0&&I(header,12)==0;
 }
 static bool Busy(){
  // A dequeued action can still be playing its movement/attack animation.
  return R(player+0x1a4)!=0||Read(player+0x1e8,1)[0]!=0;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct ClientRect {public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out ClientRect rect);
 [DllImport("user32.dll",ExactSpelling=true)] static extern bool PostMessageW(IntPtr hwnd,uint msg,IntPtr keys,IntPtr pos);
 static int ClientPoint(Target t,int width,int height,int lift=0){
  if(width<1||height<1||width>32767||height>32767||w<640||h<400)return -1;
  if(t.sx<10||t.sx>=w-10||t.sy<14||t.sy>=h-95)return -1;
  return (int)((long)t.sx*width/w)|((int)((long)Math.Max(14,t.sy-lift)*height/h)<<16);
 }
 enum AttackSlot { Basic,Left,Right }
 // In 1.045, ordinary attack modifiers use commands 4/8 with a target ID.
 // Spells, charges and scrolls have different cost and consumption rules.
 static bool AttackModifier(int kind,int id,int flags)=>kind==0&&id>=0&&id<64&&(flags&0x2000)!=0;
 static bool ReadAttack(AttackSlot slot,out int skill,out bool ranged){
  skill=31;ranged=false;
  int controller=G(0x6bbc94);
  if(controller<=65535||R(controller+12)!=world||R(controller+16)!=level||
     R(controller+24)!=map||R(controller+28)!=player)return slot==AttackSlot.Basic;
  int stats=R(player+56);
  if(stats>65535&&R(stats)==player)ranged=R(stats+0xb4c)==8;
  if(slot==AttackSlot.Basic)return true;
  int bindings=R(controller);
  if(bindings<=65535)return false;
  int entry=R(bindings+(slot==AttackSlot.Left?32:36));
  if(entry<=65535)return true;
  var binding=Read(entry,8);
  int kind=I(binding,0),id=I(binding,4);
  if(kind!=0&&id==11)return true; // Town Portal is never a combat action.
  if(kind!=0||id<0||id>=64||!AttackModifier(kind,id,G(0x620d4c+104*id)))return false;
  skill=id;
  return true;
 }
 static bool rightTurn;
 static int nearMobs,screenMobs;
 static bool RightAllowed(Options o,int near,int visible)=>
  o.RightSkill&&((!o.RightNear&&!o.RightScreen)||(o.RightNear&&near>=o.NearCount)||(o.RightScreen&&visible>=o.ScreenCount));
 static AttackSlot NextSlot(Options o,bool right){
  if(RightAllowed(o,nearMobs,screenMobs)&&(!o.LeftSkill||right))return AttackSlot.Right;
  return o.LeftSkill?AttackSlot.Left:AttackSlot.Basic;
 }
 [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref Point p);
 static bool SendButton(IntPtr hwnd,int point,AttackSlot slot,bool interruptWalk=false,bool hold=false){
  if(hwnd!=window||!CanSend(interruptWalk))return false;
  bool right=slot==AttackSlot.Right;
  uint down=right?0x204u:0x201u; // WM_RBUTTONDOWN / WM_LBUTTONDOWN
  var pos=new IntPtr(point);
  // Coordinates belong only to the button event. Never move or restore hover.
  if(!PostMessageW(hwnd,down,new IntPtr(right?2:1),pos))return false;
  try{
   // A down/up pair in one frame can leave no pressed state for the game to sample.
   for(int i=0;i<(hold?6:3)&&Running()&&Ready()&&Free();i++)Thread.Sleep(12);
  }finally{
   if(!PostMessageW(hwnd,down+1,IntPtr.Zero,pos))throw new Exception("게임 창 입력을 완료하지 못했습니다.");
  }
  return true;
 }
 static int recoveries,recoveryPosition;
 static Target sentSkill;
 static int unconfirmed;
 static long nextInterrupt;
 static int busyPosition;
 static bool Adjacent(Target t)=>t!=null&&t.type==7&&!t.detour&&Gap(tx,ty,t.x,t.y)==1;
 static void TrackSkill(Target t){
  if(!t.Same(sentSkill))unconfirmed=0;
  sentSkill=t;unconfirmed++;
 }
 static bool NeedsBasic(Target t)=>t.type==7&&!t.detour&&t.Same(sentSkill)&&unconfirmed>=2;
 static int AimLift(Target t){
  if(!Adjacent(t)||!t.Same(sentSkill))return 0;
  return (unconfirmed%3) switch {1=>16,2=>8,_=>0};
 }
 static bool ConfirmAttack(byte[] action,bool busy){
  if(!busy||sentSkill==null||I(action,0)!=7||I(action,4)!=sentSkill.id||I(action,20)==1)return false;
  unconfirmed=0;sentSkill=null;
  return true;
 }
 static bool AutoWalking(){
  if(prefs.ChaseFirst)return false;
  var action=Read(player+0x1b0,24);
  if(I(action,0)!=0||I(action,20)!=1||Read(player+0x1e8,1)[0]==0)return false;
  bool ownStep=waypoint>=0&&Now-lastProgress<=1800&&I(action,16)==((waypoint/mh)|((waypoint%mh)<<16));
  bool stalled=busySince!=0&&Now-busySince>=750&&busyPosition==tx*mh+ty&&R(player+420)==0;
  return ownStep||stalled;
 }
 static void InterruptWalk(){
  if(Now<nextInterrupt||!AutoWalking())return;
  nextInterrupt=Now+100;
  var front=Rank(Scan().Where(Adjacent),tx,ty).FirstOrDefault();
  if(front==null||!QueueAction(front,true))return;
  locked[0]=front;ResetLeg();opening=null;nextInterrupt=Now+500;
  note="인접 몬스터 공격";
 }
 static bool WindowAction(Target current,AttackSlot slot){
  // Let the game resolve its current binding, mana cost and cooldown.
  // Address only the foreground game window, without moving the OS cursor.
  if(diagnostic||!GetClientRect(window,out var rect))return false;
  int point=ClientPoint(current,rect.Right,rect.Bottom,AimLift(current));
  if(point<0||!Running()||!Free()||Busy()||R(player+36)!=level||
     R(player+0x158)!=(tx|(ty<<16)))return false;
  var header=Read(player+0x198,16);
  int here=tx*mh+ty;
  if(recoveryPosition!=here){recoveries=0;recoveryPosition=here;}
  if(recoveries>=1&&Released(header)){
   note="대기열 복구 대기 중 · 게임에서 한 칸 이동하면 자동으로 재개합니다.";
   retryAfter=Now+500;
   return false;
  }
  if(slot!=AttackSlot.Basic){
   if(current.type!=7||(!Released(header)&&!IsVacant(header)))return false;
   if(!SendButton(window,point,slot,hold:Adjacent(current)))return false;
   if(Released(header))recoveries++;
   TrackSkill(current);
   rightTurn=slot==AttackSlot.Left;
   retryAfter=Now+(Adjacent(current)?120:250);
   return true;
  }
  if(!Released(header)&&!(Adjacent(current)&&IsVacant(header)))return false;
  if(Adjacent(current)){
   if(!SendButton(window,point,AttackSlot.Left,hold:true))return false;
   if(Released(header))recoveries++;
   TrackSkill(current);rightTurn=true;
   retryAfter=Now+120;
   return true;
  }
  if(!SendButton(window,point,AttackSlot.Left))return false;
  recoveries++;retryAfter=Now+(current.type==0?135:450);
  return true;
 }
 static bool QueueAction(Target t,bool interruptWalk=false){
  if(!Running()||!Free())return false;
  Refresh();
  if(ExitZone(t.x,t.y)||(R(R(grid+4*t.x)+56*t.y+24)&0x800)!=0)return false;
  var current=t.type==0?Ground(t.x,t.y):Check(t.ptr,t.type);
  if(!t.Same(current)||current.x!=t.x||current.y!=t.y)return false;
  var attack=t.type==7?NextSlot(prefs,rightTurn):AttackSlot.Basic;
  int skill=31;bool ranged=false;
  if(t.type==7){
   if(NeedsBasic(current))attack=AttackSlot.Basic;
   if(!ReadAttack(attack,out skill,out ranged)){
    if(!interruptWalk)return WindowAction(current,attack);
    attack=AttackSlot.Basic;
   }
  }
  int detail=0,flags=256;
  if(t.type!=0){
   var tag=Read(t.ptr+(t.type==7?208:t.type==4?32:20),16);
   if(I(tag,0)!=t.type||I(tag,4)!=t.id)return false;
   detail=I(tag,8);flags=I(tag,12);
  }
  var record=ActionData(t,detail,flags,skill,ranged);
  int slot,index,table;
  if(!IdleSlot(out slot,out index,out table)){
   if(interruptWalk)return false;
   if(t.type==7&&skill==31)attack=AttackSlot.Basic;
   return WindowAction(current,attack);
  }
  var publish=new byte[8];Buffer.BlockCopy(BitConverter.GetBytes(index),0,publish,0,4);publish[4]=1;
  if(!CanSend(interruptWalk))return false;
  var h1=Read(player+0x198,16);
  if(!IsVacant(h1)||I(h1,0)!=table||R(table+index*4)!=slot)return false;
  Put(slot,record);
  if(!CanSend(interruptWalk))return false;
  var h2=Read(player+0x198,16);
  if(!h1.SequenceEqual(h2)||R(table+index*4)!=slot||!Free())return false;
  Put(player+0x1a0,publish);
  if(t.type==7){
   if(attack!=AttackSlot.Basic){TrackSkill(current);rightTurn=attack==AttackSlot.Left;retryAfter=Now+140;}
   else {sentSkill=null;unconfirmed=0;}
  }
  return true;
 }
 static long idleSince,busySince,retryAfter;
 static void ResetLeg(){
  routeOwner=0;destination=waypoint=progressAt=-1;restUntil=0;stalls=0;
 }
 static void CheckDoor(){
  if(opening==null||opening.name!="문"||gates.Any(g=>g.Same(opening)))return;
  avoid.Remove(opening.x*mh+opening.y);
  locked[3]=null;opening=null;last=attempts=0;
  ResetLeg();
 }
 static int Gap(int x,int y,int u,int v){return Math.Max(Math.Abs(x-u),Math.Abs(y-v));}
 class Pursuit {
  Target prey;
  public Target Current=>prey;
  int px,py,steps,best;
  bool moving;
  public void Begin(Target t,int x,int y){
   if(t.Same(prey))return;
   prey=t;px=x;py=y;best=t.Distance(x,y);steps=0;moving=false;
  }
  public bool Lost(Target t,int x,int y,int limit){
   if(!t.Same(prey))return false;
   int d=t.Distance(x,y);
   if(!t.detour||d<best){best=d;steps=0;moving=false;}
   else{
    if((t.x!=prey.x||t.y!=prey.y)&&d>=prey.Distance(px,py))moving=true;
    if(moving)steps+=Gap(px,py,x,y);
   }
   px=x;py=y;prey=t;
   return moving&&steps>=limit;
  }
 }
 static Pursuit chase=new Pursuit();
 static Dictionary<int,long> fled=new Dictionary<int,long>();
 static void LimitChase(List<Target> candidates){
  foreach(var m in candidates){
   if(m.type!=7)continue;
   if((!m.blockedNear&&m.Distance(tx,ty)<=2)||!m.detour)fled.Remove(m.id);
   else if(chase.Lost(m,tx,ty,prefs.ChaseLimit)){
    fled[m.id]=Now+6000;locked[0]=null;ResetLeg();chase=new Pursuit();
   }
  }
  candidates.RemoveAll(m=>m.type==7&&fled.GetValueOrDefault(m.id)>Now);
 }
 // Sample the red fill in the lower HUD only while the game is in front.
 // Count broad red rows so belt icons and isolated pixels do not count.
 static long nextSample,dangerUntil;
 static int lifeLevel=-1;
 static int RedRows(Bitmap hud){
  int rows=0;
  for(int y=0;y<hud.Height;y+=2){
   int red=0;
   for(int x=0;x<hud.Width;x+=3){
    var c=hud.GetPixel(x,y);
    if(c.R>45&&c.R>c.G*2&&c.R>c.B*1.6)red++;
   }
   if(red>=Math.Max(5,hud.Width/16))rows++;
  }
  return rows;
 }
 static void ObserveLife(int rows,long now){
  if(lifeLevel>=5&&rows<=lifeLevel-2)dangerUntil=now+3000;
  if(rows>lifeLevel||rows<=lifeLevel-2)lifeLevel=rows;
 }
 static void SampleLife(){
  if(Now<nextSample||GetForegroundWindow()!=window)return;
  nextSample=Now+160;
  if(!GetClientRect(window,out var r)||r.Right<320||r.Bottom<200)return;
  // The 1.045 life orb is centered 320 logical pixels left of center and
  // 90 above the bottom. Sample the whole fill, excluding belt slots.
  int width=100*r.Right/w,height=110*r.Bottom/h;
  var origin=new Point(Math.Max(0,r.Right/2-370*r.Right/w),r.Bottom-145*r.Bottom/h);
  if(width<1||height<1||!ClientToScreen(window,ref origin))return;
  try{
   using var hud=new Bitmap(width,height);
   using(var g=Graphics.FromImage(hud))g.CopyFromScreen(origin,Point.Empty,hud.Size);
   ObserveLife(RedRows(hud),Now);
  }catch(System.ComponentModel.Win32Exception){lifeLevel=-1;}
 }
 static void Tick(){
  RequirePlay();
  if(!Free())return;
  SampleLife();
  if(PotionTick())return;
  if(sentSkill!=null)ConfirmAttack(Read(player+0x1b0,24),Busy());
  Refresh();
  if(Busy()){
   if(busySince==0||busyPosition!=tx*mh+ty){busySince=Now;busyPosition=tx*mh+ty;}
   InterruptWalk();
   recoveries=0;
   if(Now-busySince>2500)note="게임에서 이전 행동이 끝나기를 기다리는 중";
   Thread.Sleep(25);return;
  }
  busySince=0;
  // Every walking command covers one tile. Replan immediately after a
  // displacement instead of waiting and blacklisting a valid waypoint.
  if(ArrivedElsewhere(tx*mh+ty,progressAt,waypoint)){
   ResetLeg();retryAfter=0;chase=new Pursuit();
  }
  if(recoveries>0&&!Released(Read(player+0x198,16)))recoveries=0;
  var raw=Scan();
  if(WaitingForInteraction(raw,Now))return;
  CheckDoor();
  Routes plan=null;
  // A clear adjacent enemy preempts every route in front-first mode.
  // Avoid rebuilding the dungeon graph on each close combat tick.
  var candidates=!prefs.ChaseFirst&&raw.Any(Adjacent)
   ?Rank(raw.Where(Adjacent),tx,ty):MeasureTargets(raw,ref plan);
  if(prefs.AutoRefill&&Now>=dangerUntil&&!NearbyEnemy(candidates)&&Refill())return;
  if(Now>=dangerUntil)LimitChase(candidates);
  if(waypoint>=0&&candidates.Any(c=>c.type==7&&c.x*mh+c.y==waypoint))
   ResetLeg();
  Target t=SelectTarget(candidates,ref plan);
  if(chase.Current!=null&&!chase.Current.Same(t))chase=new Pursuit();
  if(opening?.name=="배럴"){
   if(barrels.Any(b=>b.Same(opening))&&(t==null||t.detour)){
    if(Now<openingUntil)return;
    if(attempts>=3){skip[opening.id]=Now+10000;last=0;opening=null;ResetLeg();return;}
   }
   opening=null;
  }
  if(opening!=null){
   // Allow time for the interaction to finish. Combat can interrupt it.
   bool pending=opening.Same(t)||(opening.name=="문"&&t!=null&&t.detour&&routeOwner==t.id);
   if(pending&&candidates.Any(c=>c.Same(opening))){
    if(Now<openingUntil){Thread.Sleep(35);return;}
    if(attempts>=3){
     skip[opening.id]=Now+10000;
     locked[opening.Priority]=null;last=0;opening=null;return;
    }
   }
   opening=null;
  }
  var owner=t;
  if(t!=null&&!t.detour){
   waypoint=-1;stalls=0;restUntil=0;
   if(t.name!="문")destination=-1;
  }
  else t=Navigate(t,plan);
  if(stalls>=8){Status(false,"이동이 반복해서 막혀 정지했습니다.");return;}
  if(t==null){
   if(ExitZone(tx,ty))note="계단 주변은 피합니다. 통로 쪽으로 직접 이동하세요.";
   idleSince=0;Thread.Sleep(45);return;
  }
  if(last!=t.id){last=t.id;miss=attempts=0;}
  if(QueueAction(t)){
   idleSince=0;note=t.name+"   ·   "+t.x+", "+t.y;
   miss=fail=0;
   if(attempts++==0)Console.WriteLine("{0:HH:mm:ss}  {1}  ({2}, {3})",DateTime.Now,t.name,t.x,t.y);
   if(t.type==0){
    if(owner?.type==7)chase.Begin(owner,tx,ty);
    waypoint=t.x*mh+t.y;progressAt=tx*mh+ty;lastProgress=Now;
    Thread.Sleep(45);return;
   }
   if(t.type==7)chase=new Pursuit();
   if(t.type==4||t.type==5){
    opening=t;
    openingUntil=Now+900+Math.Max(Math.Abs(tx-t.x),Math.Abs(ty-t.y))*350;
   }
   // Continue observing the game during the interaction delay. A close
   // monster can interrupt loot without issuing duplicate pickup requests.
   if(t.type==4||t.type==5){
    sentSkill=null;unconfirmed=0;
    retryAfter=Math.Max(retryAfter,Now+420);
   }else if(t.type==7&&!t.Same(sentSkill))retryAfter=Now+135;
  }else if(active&&!Busy()){
   int slot,index,table;
   if(!IdleSlot(out slot,out index,out table)){
    if(idleSince==0)idleSince=Now;
    if(Now-idleSince>3500)note="행동 대기열 확인 중 · 직접 한 칸 이동하면 다시 시도합니다.";
    Thread.Sleep(40);return;
   }
   if(++miss>=4){
    if(t.type==0)avoid[t.x*mh+t.y]=Now+8000;
    else if(t.type!=7)skip[t.id]=Now+(t.type==4?12000:1500);
    last=0;
   }
   if(++fail>=32)Status(false,"행동을 전달할 수 없어 정지했습니다.");
  }
 }
 static bool WaitingForInteraction(List<Target> candidates,long now){
  if(now>=retryAfter)return false;
  if(sentSkill!=null&&sentSkill.Same(locked[0]))return true;
  return !candidates.Any(Adjacent);
 }
 static void DistanceTests(){
  int oldX=tx,oldY=ty;
  tx=ty=3;
  var r=new Routes(13,13);
  for(int y=3;y<=10;y++)r.floor[r.At(3,y)]=r.floor[r.At(5,y)]=true;
  r.floor[r.At(4,10)]=true;
  r.Search(tx,ty);
  Target Goal(int id,int type,int x,int y)=>new Target{id=id,type=type,x=x,y=y,detour=true};
  var beyond=Goal(1,5,5,3);
  var edge=Goal(2,5,5,4);
  var close=Goal(3,5,3,6);
  var enemy=Goal(4,7,5,3);
  var open=Goal(5,7,3,7);
  var drops=MeasureTargets(new List<Target>{beyond,edge,close},ref r);
  Valid(beyond.steps==16&&edge.steps==15&&close.steps==3);
  Valid(drops.SequenceEqual(new[]{close,edge}));
  var remote=MeasureTargets(new List<Target>{enemy,close},ref r);
  Valid(!NearbyEnemy(remote)&&LocalPickup(remote,ref r,100)==close);
  var mobs=MeasureTargets(new List<Target>{enemy,open},ref r);
  Valid(NearbyEnemy(mobs)&&ClosestMob(mobs,ref r)==open);
  r.floor[r.At(4,10)]=false;r.Search(tx,ty);
  Valid(MeasureTargets(new List<Target>{enemy,edge},ref r).Count==0);
  r.doors[r.At(4,3)]=new Target{type=4,name="문"};r.Search(tx,ty);
  var through=MeasureTargets(new List<Target>{enemy,beyond},ref r);
  Valid(through.Count==2&&enemy.steps==2&&beyond.steps==2&&beyond.viaDoor);
  Valid(NearbyEnemy(through)&&enemy.approach==r.At(4,3));
  prefs.Detour=false;
  Valid(MeasureTargets(new List<Target>{enemy,beyond},ref r).Count==0);
  prefs.Detour=true;
  tx=oldX;ty=oldY;
  Console.WriteLine("Walking distance, 15/16 tile loot, danger radius, sealed walls and doors passed.");
 }
 static void ResumeTests(){
  var dead=new Target{type=7,id=91,x=2,y=3};
  var next=new Target{type=7,id=92,x=4,y=3};
  var chest=new Target{type=4,id=93,x=2,y=2,name="상자"};
  Routes plan=null;
  locked[0]=dead;locked[1]=chest;waypoint=destination=37;routeOwner=dead.id;
  Valid(SelectTarget(Rank(new[]{chest,next},2,3),ref plan)==next);
  Valid(waypoint==-1&&destination==-1&&locked[1]==chest);
  Valid(SelectTarget(new List<Target>{chest},ref plan)==chest&&locked[0]==null);
  int oldHeight=mh;mh=10;
  var door=new Target{type=4,id=94,x=3,y=3,name="문"};
  gates.Add(door);opening=locked[3]=door;avoid[33]=Now+9000;
  routeOwner=next.id;waypoint=33;destination=43;restUntil=Now+1000;
  CheckDoor();Valid(opening==door&&waypoint==33);
  gates.Clear();CheckDoor();
  Valid(opening==null&&locked[3]==null&&waypoint==-1&&destination==-1&&restUntil==0&&!avoid.ContainsKey(33));
  Valid(SelectTarget(Rank(new[]{chest,next},3,3),ref plan)==next);
  mh=oldHeight;Array.Clear(locked);
  var header=new byte[16];Valid(Released(header)&&!IsVacant(header));
  foreach(int field in new[]{0,4,8,12}){
   header[field]=1;Valid(!Released(header));header[field]=0;
  }
  int oldW=w,oldH=h;w=1440;h=900;next.sx=688;next.sy=418;
  Valid(ClientPoint(next,720,450)==(344|(209<<16)));
  next.sy=899;Valid(ClientPoint(next,720,450)==-1);
  w=oldW;h=oldH;
  Console.WriteLine("Post-kill selection, open door, released queue and client coordinates passed.");
 }
 static void CombatTests(){
  var far=new Target{type=7,id=21,x=14,y=10};
  var close=new Target{type=7,id=22,x=12,y=12};
  var other=new Target{type=7,id=23,x=13,y=10};
  Routes plan=null;
  locked[0]=far;waypoint=37;routeOwner=far.id;
  Valid(Rank(new[]{other,far},10,10)[0]==other);
  close.blockedNear=true;
  Valid(Rank(new[]{close,far},10,10)[0]==far);
  close.blockedNear=false;
  Valid(SelectTarget(Rank(new[]{far,close,other},10,10),ref plan)==close);
  Valid(waypoint==-1&&routeOwner==0);
  other.x=12;
  Valid(Rank(new[]{close,other},10,10)[0]==other);
  other.x=11;
  Valid(Rank(new[]{close,other},10,10)[0]==other);
  Valid(SelectTarget(Rank(new[]{far,other},10,10),ref plan)==other);
  var tied=new Target{type=7,id=1,x=10,y=11};
  Valid(Rank(new[]{other,tied},10,10)[0]==other);
  var route=new Routes(16,16);
  Array.Fill(route.floor,true);
  route.Search(10,10);plan=route;
  other.x=13;far.x=15;far.detour=other.detour=true;
  locked[0]=far;waypoint=90;
  Valid(SelectTarget(MeasureTargets(new List<Target>{far,other},ref plan),ref plan)==other&&waypoint==-1);
  far.detour=false;
  Valid(SelectTarget(MeasureTargets(new List<Target>{far,other},ref plan),ref plan)==far);
  far.detour=true;
  for(int y=1;y<14;y++)route.floor[route.At(11,y)]=false;
  far.x=6;route.Search(10,10);locked[0]=other;
  Valid(SelectTarget(MeasureTargets(new List<Target>{far,other},ref plan),ref plan)==far);
  locked[0]=null;
  var o=new Options();
  Valid(NextSlot(o,false)==AttackSlot.Left&&NextSlot(o,true)==AttackSlot.Left);
  o.RightSkill=true;
  Valid(NextSlot(o,false)==AttackSlot.Left&&NextSlot(o,true)==AttackSlot.Right);
  o.LeftSkill=false;
  Valid(NextSlot(o,false)==AttackSlot.Right&&NextSlot(o,true)==AttackSlot.Right);
  o.RightSkill=false;
  Valid(NextSlot(o,false)==AttackSlot.Basic&&NextSlot(o,true)==AttackSlot.Basic);
  Console.WriteLine("Close monster interruption and four slot modes passed.");
 }
 static void StrategyTests(){
  var runner=new Pursuit();
  Target Enemy(int x)=>new Target{type=7,id=8,x=x,y=5,detour=true};
  runner.Begin(Enemy(8),2,5);
  Valid(!runner.Lost(Enemy(8),2,6,2)&&!runner.Lost(Enemy(8),2,7,2));
  Valid(!runner.Lost(Enemy(9),3,7,2)&&!runner.Lost(Enemy(9),3,7,2));
  Valid(runner.Lost(Enemy(10),4,7,2));
  Valid(!runner.Lost(Enemy(10),5,7,2));
  var barrel=new Target{type=4,id=85,x=5,y=5,name="배럴"};
  Valid(Openable(0x643e20,4,0)=="배럴"&&Openable(0x643e20,5,0)==null&&Openable(0x643e20,4,1)==null);
  var hit=ActionData(barrel,1,257);
  Valid(I(hit,0)==4&&I(hit,20)==4&&I(hit,28)==31);
  barrels.Add(barrel);
  var corridor=new Routes(11,11);
  for(int x=1;x<=9;x++)corridor.floor[corridor.At(x,5)]=x!=5;
  corridor.Search(4,5);
  var goal=Enemy(6);
  Valid(corridor.Approach(goal)<0);
  var through=corridor.WithBarrels();
  Valid(through.doors[through.Path(through.Approach(goal)).First()]==barrel);
  Valid(through.Explore()!=through.At(5,5));
  var fork=new Routes(12,12);
  for(int x=2;x<=9;x++)fork.floor[fork.At(x,5)]=fork.floor[fork.At(x,8)]=true;
  for(int y=5;y<=8;y++)fork.floor[fork.At(2,y)]=fork.floor[fork.At(9,y)]=true;
  foreach(int a in new[]{fork.At(4,5),fork.At(6,5),fork.At(5,8)}){
   fork.floor[a]=false;fork.doors[a]=barrel;
  }
  fork.Search(2,5,true);
  var path=fork.Path(fork.At(9,5));
  Valid(path.Contains(fork.At(5,8))&&path.Count(a=>fork.doors[a]!=null)==1);
  for(int x=2;x<=8;x++)corridor.floor[corridor.At(x,4)]=true;
  corridor.Search(4,5);
  var choices=MeasureTargets(new List<Target>{goal},ref corridor);
  Valid(SelectTarget(choices,ref corridor)==goal&&corridor.doors[corridor.At(5,5)]==null);
  barrels.Clear();locked[0]=null;
  Console.WriteLine("Pursuit limits, blocked barrel and detour tests passed.");
 }
 static void TravelTests(){
  const int hero=0x100000,area=0x200000;
  var snapshot=new byte[40];
  void Field(int offset,int value)=>BitConverter.TryWriteBytes(snapshot.AsSpan(offset),value);
  bool ReadyNow()=>Playable(snapshot,5,hero,area);
  Field(0,2);Field(8,5);Field(12,hero);Field(16,area);Field(36,34);
  Valid(ReadyNow());
  Field(36,0);Valid(!ReadyNow()); // town requested while the old level is still bound
  Field(36,34);
  foreach(int phase in new[]{3,1,5,0}){Field(0,phase);Valid(!ReadyNow());}
  Field(0,2);Field(8,0);Valid(!ReadyNow()&&!Playable(snapshot,0,hero,area));
  Field(8,6);Valid(!ReadyNow());
  Field(8,5);Field(16,area+4);Valid(!ReadyNow());
  Field(16,area);Field(12,0);Valid(!ReadyNow());
  Field(12,hero);Valid(ReadyNow());
  Console.WriteLine("Portal request, unload, loading, pause, town and stale level tests passed.");
 }
 static void PriorityTests(){
  Valid(ArrivedElsewhere(6689,6588,6587)&&!ArrivedElsewhere(6587,6588,6587)&&!ArrivedElsewhere(6588,6588,6587));
  var nearbyDrop=new Target{type=5,id=80,x=tx+1,y=ty};
  var farChest=new Target{type=4,id=81,x=tx+9,y=ty,detour=true,name="상자"};
  var nearEnemy=new Target{type=7,id=82,x=tx,y=ty+1};
  Routes emptyPlan=null;
  var objects=new List<Target>{farChest,nearbyDrop};
  Valid(LocalPickup(objects,ref emptyPlan,100)==nearbyDrop);
  locked[1]=farChest;Valid(LocalPickup(objects,ref emptyPlan,100)==null);locked[1]=null;
  retryAfter=420;Valid(WaitingForInteraction(objects,100));
  objects.Insert(0,nearEnemy);
  Valid(!WaitingForInteraction(objects,100)&&LocalPickup(objects,ref emptyPlan,100)==null);
  retryAfter=0;
  Valid(WithinLootRange(5,15)&&!WithinLootRange(5,16)&&WithinLootRange(7,16)&&WithinLootRange(4,16));
  Valid(AttackModifier(0,1,0xa8a0)&&!AttackModifier(0,7,0x4101)&&!AttackModifier(2,11,0x2000));
  var enemy=new Target{type=7,id=777,x=12,y=15};
  var strike=ActionData(enemy,0,256,1);
  Valid(I(strike,4)==777&&I(strike,16)==(12|(15<<16))&&I(strike,20)==4&&I(strike,28)==1);
  Valid(I(ActionData(enemy,0,256,1,true),20)==8);
  var o=new Options{RightSkill=true,RightNear=true,RightScreen=true};
  Valid(!RightAllowed(o,2,5)&&RightAllowed(o,3,5)&&RightAllowed(o,0,6));
  o.RightSkill=false;Valid(!RightAllowed(o,8,20));
  using(var hud=new Bitmap(168,90)){
   using(var g=Graphics.FromImage(hud))g.FillEllipse(Brushes.Red,42,5,80,80);
   ObserveLife(RedRows(hud),100);
   using(var g=Graphics.FromImage(hud))g.FillRectangle(Brushes.Black,0,0,168,32);
   ObserveLife(RedRows(hud),200);Valid(dangerUntil==3200);
  }
  var local=new Target{type=5,x=tx+1,y=ty};
  var distant=new Target{type=7,x=tx+11,y=ty};
  var pair=new List<Target>{distant,local};Routes testPlan=null;
  Valid(LocalPickup(pair,ref testPlan,3199)==null&&LocalPickup(pair,ref testPlan,3200)==local);
  distant.x--;Valid(LocalPickup(pair,ref testPlan,3200)==null);
  dangerUntil=0;lifeLevel=-1;
  var mask=new bool[81];MarkExit(mask,9,9,4,4);
  Valid(mask.Count(v=>v)==9&&mask[3*9+5]&&mask[4*9+4]&&!mask[6*9+4]);
  MarkExit(mask,9,9,0,0);Valid(mask.Count(v=>v)==13);
  var plan=new Routes(9,9);
  for(int i=0;i<81;i++)plan.floor[i]=!mask[i];
  plan.Search(2,4);
  var path=plan.Path(plan.At(6,4));Valid(path.Count>0&&!path.Any(a=>mask[a]));
  int oldX=tx,oldY=ty;tx=2;ty=4;
  var front=new Target{type=7,id=101,x=2,y=5};
  var far=new Target{type=7,id=102,x=6,y=4,detour=true};
  locked[0]=far;
  var both=MeasureTargets(new List<Target>{far,front},ref plan);
  Valid(!prefs.ChaseFirst&&ClosestMob(both,ref plan)==front);
  prefs.ChaseFirst=true;
  Valid(ClosestMob(both,ref plan)==far);
  Array.Fill(plan.floor,false);plan.Search(tx,ty);
  both=MeasureTargets(both,ref plan);
  Valid(ClosestMob(both,ref plan)==front);
  prefs.ChaseFirst=false;locked[0]=null;
  Valid(AimLift(front)==0);
  TrackSkill(front);Valid(!NeedsBasic(front)&&AimLift(front)==16);TrackSkill(front);
  Valid(NeedsBasic(front)&&!NeedsBasic(far));
  Valid(AimLift(front)==8&&AimLift(far)==0);
  TrackSkill(front);
  var second=new Target{type=7,id=103,x=3,y=5};
  Valid(ClosestMob(both,ref plan)==front);
  Valid(ClosestMob(Rank(new[]{front,second,far},tx,ty),ref plan)==second);
  var action=ActionData(front,0,0);
  Valid(!ConfirmAttack(action,false)&&!ConfirmAttack(ActionData(far,0,0),true));
  Valid(ConfirmAttack(action,true)&&!NeedsBasic(front)&&AimLift(front)==0);
  sentSkill=null;unconfirmed=0;tx=oldX;ty=oldY;
  var header=new byte[16];header[2]=1;
  foreach(int n in new[]{8,16,24,32,36,54,81,121}){
   header[4]=(byte)n;header[12]=0;Valid(IsVacant(header));
   header[12]=1;Valid(!IsVacant(header));
  }
  header[12]=0;header[4]=25;Valid(!IsVacant(header));
  Console.WriteLine("Stair exclusion, adjacent and pursuit priorities, attack fallback and queue sizes passed.");
 }
 static void Test(){
  PriorityTests();
  TravelTests();
  var rise=Chime(true);var fall=Chime(false);
  Valid(!rise.SequenceEqual(fall)&&ToggleKey==(int)Keys.X);
  foreach(var wav in new[]{rise,fall}){
   Valid(I(wav,4)==wav.Length-8&&I(wav,40)==wav.Length-44&&I(wav,24)==44100);
   int peak=0;
   for(int i=44;i<wav.Length;i+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(wav,i)));
   Valid(peak>3000&&peak<16000&&BitConverter.ToInt16(wav,wav.Length-2)==0);
   using(var sound=new SoundPlayer(new MemoryStream(wav))){sound.Load();Valid(sound.IsLoadCompleted);}
  }
  Console.WriteLine("X toggle and two chime WAVs passed.");
  RouteTests();
  DistanceTests();
  ResumeTests();
  CombatTests();
  StrategyTests();
  var mixed=new[]{new Target{id=1,type=5,x=11,y=10,name="레어"},
   new Target{id=2,type=7,x=13,y=13},new Target{id=3,type=7,x=13,y=10},
   new Target{id=4,type=7,x=14,y=10},new Target{id=5,type=5,x=10,y=10,name="골드"},
   new Target{id=6,type=4,x=10,y=11,name="문"},new Target{id=7,type=4,x=12,y=10,name="책장"}};
  Valid(Rank(mixed,10,10).Select(t=>t.id).SequenceEqual(new[]{3,2,4,7,5,1,6}));
  var a=new Target{id=8,type=4,x=11,y=10,name="상자"};
  var b=new Target{id=9,type=4,x=14,y=10,name="상자"};
  Routes plan=null;
  Valid(SelectTarget(Rank(new[]{a,b,mixed[4]},10,10),ref plan)==a);
  Valid(SelectTarget(Rank(new[]{a,b,mixed[4]},14,10),ref plan)==a);
  Valid(SelectTarget(Rank(new[]{a,b,mixed[1]},14,10),ref plan)==mixed[1]);
  Valid(SelectTarget(Rank(new[]{a,b},14,10),ref plan)==a);
  Valid(SelectTarget(Rank(new[]{b,mixed[4]},14,10),ref plan)==b);
  Array.Clear(locked,0,locked.Length);
  
  Console.WriteLine("Priority, target retention and resumption tests passed.");
  foreach(int state in new[]{0,2,5,6})Valid(Openable(0x644540,34,state)==null);
  foreach(int state in new[]{1,3,4})Valid(Openable(0x644540,34,state)=="문");
  foreach(int kind in new[]{6,12,18,19,20}){
   Valid(Openable(0x644348,kind,1)==null);
   foreach(int state in new[]{0,2,3})Valid(Openable(0x644348,kind,state)==(kind<18?"책장":"상자"));
  }
  foreach(int kind in new[]{2,8,17,24,39,65})Valid(Openable(0x644348,kind,0)==null);
  Valid(Rank(mixed,13,12).First().id==2);
  Valid(Loot(0x637010,0,0)=="레어"&&Loot(0x63ca78,0,0)=="유니크");
  foreach(int v in new[]{0x6365d8,0x636cb0,0x637380,0x636828,0})Valid(Loot(v,4,11)==null);
  for(int id=25;id<=27;id++){
   Valid(Loot(0x636a70,id,49)==null&&Loot(0x636a70,id,50)=="골드");
   Valid(Loot(0x636a70,id,5000)=="골드");
  }
  for(int id=0;id<=14;id++)Valid((Loot(0x636f00,id,0)!=null)==(id==2||id==4||id==6));
  for(int spell=0;spell<42;spell++)for(int i=0;i<3;i++){
   Valid(Loot(0x636710,34+i,spell)=="마법책");
   Valid((Loot(0x637258,15+i,spell)!=null)==(spell==11));
  }
  for(int i=-5;i<=5;i++)for(int j=-5;j<=5;j++){
   Valid(Line(0,0,i,j,(x,y)=>true));
   if(Math.Max(Math.Abs(i),Math.Abs(j))>1)Valid(!Line(0,0,i,j,(x,y)=>false));
  }
  Valid(!Line(0,0,1,1,(x,y)=>x!=1||y!=0));
  var original=solidity;
  solidity=new byte[]{0,1};
  byte[] cell=new byte[36];
  Valid(FloorTile(cell,0));
  cell[25]=8;Valid(!FloorTile(cell,0));
  cell[25]=0;cell[24]=0xbe;Valid(!FloorTile(cell,0));
  cell[24]=8;Valid(FloorTile(cell,0));
  cell[20]=1;Valid(!FloorTile(cell,0));
  solidity=original;
  Console.WriteLine("Target ranking, objects, filter and path tests passed.");
 }
 [STAThread]
 static void Main(string[] args){
  Application.SetHighDpiMode(HighDpiMode.SystemAware);
  Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
  if(args.Length>0){
   diagnostic=true;Test();SettingsTest();PotionTest();
   if(args[0]=="test")return;
   if(args[0]=="preview"){Preview();return;}
   using(var p=Process.GetProcessById(int.Parse(args[0]))){window=p.MainWindowHandle;Attach(p);}
   Routes plan=null;var list=MeasureTargets(Scan(),ref plan);var chosen=SelectTarget(list,ref plan);
   var step=chosen==null||chosen.detour?Navigate(chosen,plan):chosen;
   int a,i,t;Console.WriteLine("Read only: dungeon {0}, player {1},{2}, planned {3}, empty action slot {4}",R(world+188),tx,ty,step==null?"wait":step.name,IdleSlot(out a,out i,out t));
   var record=Read(player+0x1b0,56);
   int type=I(record,0);
   if(new[]{0,4,5,7}.Contains(type)){
    var test=new Target{type=type,id=I(record,4),x=X(I(record,16)),y=Y(I(record,16))};
    var expected=ActionData(test,I(record,8),I(record,12));
    record[14]=record[15]=0;
    Console.WriteLine("Observed type {0}, command {1}, same fields {2}",type,I(record,20),expected.Take(44).SequenceEqual(record.Take(44)));
   }
   return;
  }
  using(var mutex=new Mutex(false,"Local\\BelzebubHunt1045")){
   if(!mutex.WaitOne(0)){MessageBox.Show("이미 실행 중입니다. 작업 표시줄에서 벨제붑 자동사냥을 선택하세요.");return;}
   prefs=Options.Load();
   if(string.IsNullOrEmpty(prefs.GameFile)){
    prefs.GameFile=FindGame();
    if(prefs.GameFile.Length>0){
     try{prefs.Save();}catch{note="게임 위치를 찾았습니다. 저장 및 적용을 눌러 주세요.";}
    }
   }
   if(!Available(prefs.GameFile))note="게임 위치 탭에서 벨제붑 실행 파일을 선택하세요.";
   using(var ui=new Dashboard()){
    var worker=new Thread(Loop){IsBackground=true};
    worker.Start();Application.Run(ui);quit=true;
    worker.Join(1200);
   }
  }
 }
 static void Loop(){
  while(!quit){
   try{
    if(active){if(Running())Tick();}
    else{
     if(Key(End)){quit=true;break;}
     if(TogglePressed()){
      window=GetForegroundWindow();
      using(var p=Process.GetProcessById(Foreground())){
       if(p.ProcessName.StartsWith("Belzebub",StringComparison.OrdinalIgnoreCase)){
        Attach(p);idleSince=0;Status(true,"사냥 중");
       }
      }
     }
    }
   }catch(TravelStop e){EndTravel(e.Message);}
   catch(Exception e){
    bool travel=false;
    if(active){try{travel=!Ready();}catch{travel=true;}}
    if(travel)EndTravel(TravelNote);else Status(false,e.Message);
   }
   Thread.Sleep(active?18:35);
  }
  if(proc!=IntPtr.Zero)CloseHandle(proc);
 }
}


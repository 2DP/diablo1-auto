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
  idleSince=busySince=retryAfter=0;recoveries=0;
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
 static void Attach(Process p){
  string path=p.MainModule.FileName;
  if(!diagnostic&&!SameInstall(path,prefs.GameFile))throw new Exception("게임 위치 탭에서 실행 중인 게임 파일을 지정하세요.");
  if(!SupportedFile(path))throw new Exception("지원하는 Belzebub.exe 또는 Belzebub-ChainFix.exe를 선택하세요.");
  if(proc!=IntPtr.Zero)CloseHandle(proc);
  pid=p.Id;delta=p.MainModule.BaseAddress.ToInt32()-0x400000;proc=OpenProcess(diagnostic?0x10:0x38,false,pid);
  if(proc==IntPtr.Zero)throw new Exception("게임과 같은 권한으로 실행하세요.");
  player=G(0x6bbd18);map=R(player+28);level=R(player+36);world=R(player+32);
  view=R(player+24);grid=R(map);
  int size=R(map+4);mw=X(size);mh=Y(size);
  Valid(mw>=8&&mw<=512&&mh>=8&&mh<=512);
  int sol=R(map+24),count=R(sol+8);
  Valid(count>0&&count<65536&&Read(sol+12,1)[0]!=0);
  solidity=Read(R(sol+4),count);
  Refresh();
 }
 static void Refresh(){
  Valid(player==G(0x6bbd18)&&level==R(player+36)&&world==R(player+32)&&map==R(player+28)&&grid==R(map)&&R(level+12)==player&&R(level)==world&&R(level+4)==map&&view==G(0x6bbd74));
  if(!diagnostic && R(world+0xbc)==0)throw new Exception("마을에서는 작동하지 않습니다.");
  byte[] v=Read(view,48);w=I(v,0);h=I(v,4);cx=I(v,40);cy=I(v,44);
  int pos=R(player+0x158);tx=X(pos);ty=Y(pos);
  Valid(tx>0&&tx<mw&&ty>0&&ty<mh&&w>=640&&h>=400);
 }
 static bool Clear(int x,int y){
  if(x<1||y<1||x>=mw||y>=mh)return false;
  byte[] t=Read(R(grid+4*x)+56*y,36);
  return X(I(t,0))==x&&Y(I(t,0))==y&&FloorTile(t,0);
 }
 // Tile coordinates use the game's isometric axes. The automap stores one
 // discovery bit per 2x2 group, at the even/even coordinate.
 class Routes {
  public readonly int width,height;
  public bool[] floor,seen;
  public Target[] doors;
  public int[] prev,dist;
  public int start;
  public Routes(int w,int h){
   width=w;height=h;floor=new bool[w*h];seen=new bool[w*h];doors=new Target[w*h];
   prev=new int[w*h];dist=new int[w*h];
  }
  public int At(int x,int y){return x*height+y;}
  public int U(int key){return key/height;}
  public int V(int key){return key%height;}
  public bool Inside(int x,int y){return x>0&&y>0&&x<width-1&&y<height-1;}
  public bool FreeAt(int x,int y){return Inside(x,y)&&floor[At(x,y)];}
  public void Search(int x,int y){
   start=At(x,y);
   for(int i=0;i<prev.Length;i++)prev[i]=-1;
   var q=new Queue<int>();q.Enqueue(start);prev[start]=start;dist[start]=0;
   while(q.Count>0){
    int a=q.Dequeue(),u=U(a),v=V(a);
    for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++){
     int i=u+dx,j=v+dy;if(!Inside(i,j))continue;
     int b=At(i,j);
     if(prev[b]>=0||(!floor[b]&&doors[b]==null))continue;
     if(dx!=0&&dy!=0&&(!FreeAt(i,v)||!FreeAt(u,j)||doors[a]!=null||doors[b]!=null))continue;
     prev[b]=a;dist[b]=dist[a]+1;q.Enqueue(b);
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
   return goal>=0?goal:Nearest(a=>doors[a]!=null);
  }
  public int Approach(Target t){
   int best=-1;
   for(int x=t.x-1;x<=t.x+1;x++)for(int y=t.y-1;y<=t.y+1;y++){
    if(!Inside(x,y))continue;
    int a=At(x,y);
    if(a==start||!floor[a]||prev[a]<0||!Line(x,y,t.x,t.y,FreeAt))continue;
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
    r.floor[a]=FloorTile(col,off);
    if((i&1)==0&&(j&1)==0&&(I(col,off+24)&512)!=0)
     for(int dx=0;dx<2&&i+dx<mw;dx++)for(int dy=0;dy<2&&j+dy<mh;dy++)r.seen[r.At(i+dx,j+dy)]=true;
   }
  }
  foreach(int a in walked)r.seen[a]=true;
  foreach(var t in gates){
   int a=r.At(t.x,t.y);r.floor[a]=false;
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
  // The door's name table distinguishes closed from open, blocked and locked.
  if(vt==0x644540)return prefs.Door&&(state==1||state==3||state==4)?"문":null;
  if(vt!=0x644348||(state!=0&&state!=2&&state!=3))return null;
  if(kind==6||kind==12)return prefs.Shelf?"책장":null;
  if(kind>=18&&kind<=20)return prefs.Chest[kind-18]?"상자":null;
  return null;
 }
 class Target{
  public int ptr,id,type,x,y,sx,sy;
  public bool detour;
  public int approach=-1;
  public int Priority {get{
   if(type==7)return 0;
   if(type==4)return name=="문"?3:1;
   return 2;
  }}
  public bool Same(Target t){return t!=null&&id==t.id&&ptr==t.ptr&&type==t.type&&name==t.name;}
  public string name;
 }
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
  if(x<=0||y<=0||x>=mw||y>=mh)return null;
  var target=new Target{ptr=ptr,id=id,type=type,x=x,y=y,sx=sx,sy=sy,name=name};
  if(scanning&&name=="문")gates.Add(target);
  bool outside=sx<10||sx>=w-10||sy<14||sy>=h-95;
  if(outside&&!(scanning&&!mob&&target.Same(locked[target.Priority])))return null;
  int d=Math.Max(Math.Abs(tx-x),Math.Abs(ty-y));
  if(d>Math.Min(72,w/32+h/32))return null;
  target.detour=outside||d>(mob?prefs.Range:1)||!Line(tx,ty,x,y,Clear)||(type==5&&!Clear(x,y));
  if(target.detour&&!scanning)return null;
  return target;
 }
 static List<Target> Rank(IEnumerable<Target> targets,int px,int py){
  return targets.OrderBy(t=>t.Priority)
   .ThenBy(t=>t.Same(locked[t.Priority])?0:1)
   .ThenBy(t=>(t.x-px)*(t.x-px)+(t.y-py)*(t.y-py))
   .ThenBy(t=>t.id).ToList();
 }
 static Target SelectTarget(List<Target> candidates,ref Routes plan){
  // Discard a dead/vanished monster before resuming a suspended route.
  if(locked[0]!=null&&!candidates.Any(c=>c.Same(locked[0]))){
   locked[0]=null;
   ResetLeg();
  }
  foreach(var t in candidates){
   if(t.detour){
    if(!prefs.Detour&&!Line(tx,ty,t.x,t.y,Clear))continue;
    if(plan==null)plan=Dungeon();
    t.approach=plan.Approach(t);
    if(t.approach<0)continue;
   }
   locked[t.Priority]=t;
   return t;
  }
  return null;
 }
 static List<Target> Scan(){
  Refresh();var targets=new List<Target>();
  gates.Clear();walked.Add(tx*mh+ty);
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
  return Rank(targets,tx,ty);
 }
 static bool Free(){return !Key(1)&&!Key(2)&&!Key(16)&&!Key(17)&&!Key(18);}
 // The game consumes one 56-byte value per step. Only reuse an existing
 // empty slot. Never allocate in the game or change its pointer table.
 [DllImport("kernel32.dll")] static extern bool WriteProcessMemory(IntPtr h,IntPtr address,byte[] data,int count,out IntPtr written);
 static void Put(int address,byte[] value){
  IntPtr count;
  Valid(!diagnostic&&active&&WriteProcessMemory(proc,new IntPtr(address),value,value.Length,out count)&&count.ToInt64()==value.Length);
 }
 static byte[] ActionData(Target t,int detail,int flags){
  var words=new int[14];
  words[0]=t.type;words[1]=t.type==0?-1:t.id;words[2]=detail;words[3]=flags&65535;
  words[4]=t.x|(t.y<<16);
  words[5]=t.type==0?1:t.type==7?4:2;
  if(t.type==7)words[7]=31; // ATTACK in the skill table
  var bytes=new byte[56];Buffer.BlockCopy(words,0,bytes,0,56);return bytes;
 }
 static bool IsVacant(byte[] header){
  int cap=I(header,4);
  return I(header,0)>65535&&cap>=8&&cap<=1024&&(cap&(cap-1))==0&&I(header,8)==0&&I(header,12)==0;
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
 static int ClientPoint(Target t,int width,int height){
  if(width<1||height<1||width>32767||height>32767||w<640||h<400)return -1;
  if(t.sx<10||t.sx>=w-10||t.sy<14||t.sy>=h-95)return -1;
  return (int)((long)t.sx*width/w)|((int)((long)t.sy*height/h)<<16);
 }
 static int recoveries,recoveryPosition;
 static bool RecoverQueue(Target current){
  // The game destroys the deque on a cancelled walk. Let its own input
  // handler recreate it. Never reuse a released slot or move the OS pointer.
  if(diagnostic||!GetClientRect(window,out var rect))return false;
  int point=ClientPoint(current,rect.Right,rect.Bottom);
  if(point<0||!Running()||!Free()||Busy()||R(player+36)!=level||
     R(player+0x158)!=(tx|(ty<<16))||!Released(Read(player+0x198,16)))return false;
  int here=tx*mh+ty;
  if(recoveryPosition!=here){recoveries=0;recoveryPosition=here;}
  if(recoveries>=3){
   note="대기열 복구 대기 중 · 게임에서 한 칸 이동하면 자동으로 재개합니다.";
   retryAfter=Now+500;
   return false;
  }
  var pos=new IntPtr(point);
  if(!PostMessageW(window,0x201,new IntPtr(1),pos))return false;
  if(!PostMessageW(window,0x202,IntPtr.Zero,pos))throw new Exception("게임 창 입력을 완료하지 못했습니다.");
  recoveries++;retryAfter=Now+450;
  return true;
 }
 static bool QueueAction(Target t){
  if(!Running()||!Free())return false;
  Refresh();
  var current=t.type==0?Ground(t.x,t.y):Check(t.ptr,t.type);
  if(!t.Same(current)||current.x!=t.x||current.y!=t.y)return false;
  int detail=0,flags=256;
  if(t.type!=0){
   var tag=Read(t.ptr+(t.type==7?208:t.type==4?32:20),16);
   if(I(tag,0)!=t.type||I(tag,4)!=t.id)return false;
   detail=I(tag,8);flags=I(tag,12);
  }
  var record=ActionData(t,detail,flags);
  int slot,index,table;
  if(!IdleSlot(out slot,out index,out table))
   return Released(Read(player+0x198,16))&&RecoverQueue(current);
  var publish=new byte[8];Buffer.BlockCopy(BitConverter.GetBytes(index),0,publish,0,4);publish[4]=1;
  if(!Running()||!Free()||Busy()||R(player+0x158)!=(tx|(ty<<16))||R(player+36)!=level)return false;
  var h1=Read(player+0x198,16);
  if(!IsVacant(h1)||I(h1,0)!=table||R(table+index*4)!=slot)return false;
  Put(slot,record);
  var h2=Read(player+0x198,16);
  if(!h1.SequenceEqual(h2)||R(table+index*4)!=slot||!Running()||!Free())return false;
  Put(player+0x1a0,publish);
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
 static void Tick(){
  if(!Free()||Now<retryAfter)return;
  Refresh();
  if(Busy()){
   recoveries=0;
   if(busySince==0)busySince=Now;
   if(Now-busySince>2500)note="게임에서 이전 행동이 끝나기를 기다리는 중";
   Thread.Sleep(25);return;
  }
  busySince=0;
  if(recoveries>0&&!Released(Read(player+0x198,16)))recoveries=0;
  var candidates=Scan();
  CheckDoor();
  if(waypoint>=0&&candidates.Any(c=>c.type==7&&c.x*mh+c.y==waypoint))
   ResetLeg();
  Routes plan=null;
  Target t=SelectTarget(candidates,ref plan);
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
  if(t!=null&&!t.detour){
   waypoint=-1;stalls=0;restUntil=0;
   if(t.name!="문")destination=-1;
  }
  else t=Navigate(t,plan);
  if(stalls>=8){Status(false,"이동이 반복해서 막혀 정지했습니다.");return;}
  if(t==null){idleSince=0;Thread.Sleep(45);return;}
  if(last!=t.id){last=t.id;miss=attempts=0;}
  if(QueueAction(t)){
   idleSince=0;note=t.name+"   ·   "+t.x+", "+t.y;
   miss=fail=0;
   if(attempts++==0)Console.WriteLine("{0:HH:mm:ss}  {1}  ({2}, {3})",DateTime.Now,t.name,t.x,t.y);
   if(t.type==0){
    waypoint=t.x*mh+t.y;progressAt=tx*mh+ty;lastProgress=Now;
    Thread.Sleep(45);return;
   }
   if(t.type==4||t.type==5){
    opening=t;
    openingUntil=Now+900+Math.Max(Math.Abs(tx-t.x),Math.Abs(ty-t.y))*350;
   }
   else if(attempts>=(t.type==7?35:4)){skip[t.id]=Now+4000;last=0;}
   long until=Now+(t.type==7?135:420);
   while(Now<until&&Running())Thread.Sleep(12);
  }else if(active&&!Busy()){
   int slot,index,table;
   if(!IdleSlot(out slot,out index,out table)){
    if(idleSince==0)idleSince=Now;
    if(Now-idleSince>3500)note="행동 대기열 확인 중 · 직접 한 칸 이동하면 다시 시도합니다.";
    Thread.Sleep(40);return;
   }
   if(++miss>=4){
    if(t.type==0)avoid[t.x*mh+t.y]=Now+8000;
    else skip[t.id]=Now+(t.type==4?12000:1500);
    last=0;
   }
   if(++fail>=32)Status(false,"행동을 전달할 수 없어 정지했습니다.");
  }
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
 static void Test(){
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
  ResumeTests();
  var mixed=new[]{new Target{id=1,type=5,x=11,y=10,name="레어"},
   new Target{id=2,type=7,x=13,y=13},new Target{id=3,type=7,x=13,y=10},
   new Target{id=4,type=7,x=14,y=10},new Target{id=5,type=5,x=10,y=10,name="골드"},
   new Target{id=6,type=4,x=10,y=11,name="문"},new Target{id=7,type=4,x=12,y=10,name="책장"}};
  Valid(Rank(mixed,10,10).Select(t=>t.id).SequenceEqual(new[]{3,4,2,7,5,1,6}));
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
   diagnostic=true;Test();SettingsTest();
   if(args[0]=="test")return;
   if(args[0]=="preview"){Preview();return;}
   using(var p=Process.GetProcessById(int.Parse(args[0]))){window=p.MainWindowHandle;Attach(p);}
   var list=Scan();Routes plan=null;var chosen=SelectTarget(list,ref plan);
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
   }catch(Exception e){Status(false,e.Message);}
   Thread.Sleep(active?18:35);
  }
  if(proc!=IntPtr.Zero)CloseHandle(proc);
 }
}


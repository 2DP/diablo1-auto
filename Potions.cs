using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

partial class Hunt {
 static int hpModule;
 static double HealthValue(byte[] data,byte[] layout){
  if(layout.Length!=128||data.Length!=16)return double.NaN;
  int used=0;
  byte[] number=new byte[8];
  for(int i=0;i<16;i++){
   int k=I(layout,4*i);
   if(k<0||k>=16||(used&(1<<k))!=0)return double.NaN;
   used|=1<<k;
   int part=(data[k]-layout[64+4*i])&255;
   if((part&((i&1)==0?15:240))!=0)return double.NaN;
   number[i/2]|=(byte)part;
  }
  double hp=BitConverter.ToDouble(number);
  return hp>=0&&hp<1000000?hp:double.NaN;
 }
 static double Health(){
  int stats=R(player+56);
  if(stats<=65535||hpModule<=65535||R(stats)!=player)return double.NaN;
  return HealthValue(Read(stats+0x2d94,16),Read(hpModule+0x93a8,128));
 }
 static int Pack(){
  int p=R(player+68);
  return p>65535&&R(p)-delta==0x645c7c&&R(p+4)==player&&R(p+56)==4&&R(p+60)==10?p:0;
 }
 static int BeltSize(int p){
  int rows=R(p+220)+1;
  return rows>=1&&rows<=5?rows*5:0;
 }
 static int[] Belt(int p){
  int n=BeltSize(p);
  if(n==0)return Array.Empty<int>();
  byte[] slots=Read(p+72,n*4);
  return Enumerable.Range(0,n).Select(i=>I(slots,4*i)).ToArray();
 }
 static int BagCell(int p,int index){
  int rows=R(p+8);
  if(rows<=65535||index<0||index>=40)return 0;
  int row=R(rows+4*(index/10));
  return row>65535?R(row+4*(index%10)):0;
 }
 static int HealingRank(int kind)=>kind switch {4=>0,0=>1,2=>2,6=>3,_=>99};
 static int PotionRank(int ptr){
  if(ptr<=65535)return 99;
  var item=Read(ptr,28);
  return I(item,0)-delta==0x636f00&&I(item,20)==5&&I(item,24)>0?HealingRank(I(item,12)):99;
 }
 static bool GameKey(int key,int scan,bool down){
  int flags=(scan<<16)|1;
  if(!down)flags|=unchecked((int)0xc0000000);
  return PostMessageW(window,down?0x100u:0x101u,new IntPtr(key),new IntPtr(flags));
 }
 static bool Tap(int key,int scan){
  if(!GameKey(key,scan,true))return false;
  try{Thread.Sleep(35);}finally{if(!GameKey(key,scan,false))throw new Exception("키 입력 해제 실패");}
  return true;
 }
 [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd,ref Point pt);
 static bool InventoryOpen(int panel)=>panel>65535&&R(input+144)==panel&&R(input+24)==panel&&R(panel+16)==player;
 static long nextDrink,nextRefill;
 static double lastLow=double.PositiveInfinity;
 static int usedSlot,usedBottle;
 static bool Low(double hp,int limit)=>hp>0&&hp<limit;
 static double ObserveLow(double hp,double previous)=>hp<previous?double.PositiveInfinity:hp;
 static int Best(int count,Func<int,int> rank){
  int best=99,slot=-1;
  for(int i=0;i<count&&best!=0;i++){
   int r=rank(i);
   if(r<best){best=r;slot=i;}
  }
  return slot;
 }
 static bool ClearPanels()=>R(input+140)==0&&R(input+144)==0&&R(input+148)==0&&R(input+152)==0&&X(R(input+172))==0;
 static bool PotionTick(){
  if(!prefs.AutoHeal&&!prefs.AutoRefill)return false;
  int pack=Pack();
  Valid(pack!=0);
  if(R(pack+204)!=0)throw new Exception("손에 든 아이템을 내려놓고 다시 시작하세요.");
  if(!ClearPanels())return true;
  if(!prefs.AutoHeal)return false;
  double hp=Health();
  if(double.IsNaN(hp))throw new Exception("HP를 확인할 수 없습니다.");
  if(hp==0)throw new TravelStop();
  if(!Low(hp,prefs.HealBelow)){lastLow=double.PositiveInfinity;return false;}
  // Rearm on fresh damage. A threshold above max HP must not drain the belt.
  lastLow=ObserveLow(hp,lastLow);
  if(Now<nextDrink)return false;
  if(!double.IsPositiveInfinity(lastLow)&&R(pack+72+4*usedSlot)!=usedBottle)return false;
  var belt=Belt(pack);
  int slot=Best(Math.Min(5,belt.Length),i=>PotionRank(belt[i]));
  if(slot<0)return prefs.AutoRefill&&Refill();
  if(!Running()||!Free()||!Ready()||!ClearPanels()||Pack()!=pack||
     R(pack+204)!=0||R(pack+72+slot*4)!=belt[slot]||PotionRank(belt[slot])>=99||
     !Low(Health(),prefs.HealBelow))return false;
  if(Tap(49+slot,2+slot)){
   lastLow=hp;usedSlot=slot;usedBottle=belt[slot];
   nextDrink=Now+1500;note="회복 포션 사용 · 벨트 "+(slot+1);
   return true;
  }
  return false;
 }
 static bool WaitFor(Func<bool> condition){
  for(int n=0;n<20;n++){if(condition())return true;Thread.Sleep(15);}
  return condition();
 }
 // Belzebub checks the keyboard state as well as the mouse message.
 // Only the Shift key uses SendInput. The click goes to the game window.
 [StructLayout(LayoutKind.Explicit,Size=40)]
 struct KeyboardInput64 {
  [FieldOffset(0)] public uint type;
  [FieldOffset(10)] public ushort scan;
  [FieldOffset(12)] public uint flags;
 }
 [DllImport("user32.dll")]
 static extern uint SendInput(uint count,ref KeyboardInput64 input,int size);
 static bool ShiftKey(bool down){
  var key=new KeyboardInput64{type=1,scan=0x2a,flags=down?8u:10u};
  return SendInput(1,ref key,Marshal.SizeOf<KeyboardInput64>())==1;
 }
 static bool WithShift(Func<bool,bool> shift,Func<bool> click){
  if(!shift(true))return false;
  try{return click();}
  finally{
   if(!shift(false)&&!shift(false))throw new Exception("Shift 해제 실패 · Shift 키를 눌렀다 놓으세요.");
  }
 }
 static bool ShiftClick(IntPtr point,Func<bool> check){
  if(!Free()||Key(91)||Key(92)||GetForegroundWindow()!=window)return false;
  return WithShift(ShiftKey,()=>{
   if(!WaitFor(()=>Key(0xa0)))return false;
   Thread.Sleep(50);
   if(!check()||!Key(0xa0)||Key(0xa1)||Key(17)||Key(18)||Key(91)||Key(92)||
      Key(1)||Key(2)||GetForegroundWindow()!=window)return false;
   if(!PostMessageW(window,0x201,new IntPtr(5),point))return false;
   try{Thread.Sleep(35);}
   finally{if(!PostMessageW(window,0x202,new IntPtr(4),point))throw new Exception("클릭 해제 실패");}
   Thread.Sleep(35);
   return true;
  });
 }
 static bool Filled(int bottle,int source,int hand,int[] belt)=>
  bottle>65535&&source==0&&hand==0&&belt.Contains(bottle);
 static int RefillCount(int[] belt,Func<int,int> rank){
  int empty=belt.Count(p=>p==0);
  return empty>0&&3*belt.Count(p=>p!=0&&rank(p)<99)<=belt.Length?empty:0;
 }
 static int FillBatch(int limit,Func<bool> transfer){
  int moved=0;
  while(moved<limit&&transfer())moved++;
  return moved;
 }
 static bool Refill(){
  if(Now<nextRefill)return false;
  nextRefill=Now+1000;
  int pack=Pack();
  if(pack==0||R(pack+204)!=0||!ClearPanels())return false;
  // Check the threshold once, not after each successful transfer.
  int limit=RefillCount(Belt(pack),PotionRank);
  if(limit==0)return false;
  int FindBottle()=>Best(40,i=>PotionRank(BagCell(pack,i)));
  if(FindBottle()<0)return false;
  int panel=R(input+24);
  var cursor=Cursor.Position;
  bool Stable()=>Running()&&Ready()&&Pack()==pack&&Cursor.Position==cursor&&
    R(input+24)==panel&&R(input+140)==0&&R(input+148)==0&&R(input+152)==0;
  bool Allowed()=>Free()&&Stable();
  if(panel<=65535||!Allowed()||!ClearPanels()||
     !GetClientRect(window,out var rect)||w<800||h<420)return false;
  var restore=cursor;
  if(!ScreenToClient(window,ref restore))return false;
  IntPtr PointAt(int x,int y)=>new IntPtr((x*rect.Right/w)|((y*rect.Bottom/h)<<16));
  bool Transfer(){
   if(!Allowed()||!InventoryOpen(panel)||R(pack+204)!=0||!Belt(pack).Contains(0))return false;
   int index=FindBottle();
   if(index<0)return false;
   int bottle=BagCell(pack,index);
   if(PotionRank(bottle)>=99)return false;
   var source=PointAt(w/2+230+29*(index%10),h/2-5+29*(index/10));
   bool SourceReady()=>Stable()&&InventoryOpen(panel)&&R(panel+124)==100+index&&
     R(pack+204)==0&&BagCell(pack,index)==bottle&&PotionRank(bottle)<99&&Belt(pack).Contains(0);
   // Select only the inventory cell. The game chooses the belt slot.
   if(!PostMessageW(window,0x200,IntPtr.Zero,source)||!WaitFor(()=>R(panel+124)==100+index)||
      !SourceReady()||!ShiftClick(source,SourceReady))return false;
   WaitFor(()=>!Key(0xa0));
   bool moved=WaitFor(()=>Running()&&Ready()&&Pack()==pack&&Filled(bottle,BagCell(pack,index),R(pack+204),Belt(pack)));
   if(!moved)throw new Exception("Shift+클릭 보충 실패 · 인벤토리를 확인하세요.");
   return true;
  }
  nextRefill=Now+5000;
  if(!Tap(73,23))return false;
  try{
   if(!WaitFor(()=>InventoryOpen(panel))||!Allowed())return true;
   int count=FillBatch(limit,Transfer);
   if(count>0){nextRefill=Now+1000;note="회복 포션 "+count+"개 보충 완료";}
  }finally{
   if(Allowed()&&InventoryOpen(panel)){
    if(R(pack+204)!=0)throw new Exception("보충 중단 · 손에 든 포션을 내려놓으세요.");
    if(Allowed()&&InventoryOpen(panel)&&Tap(73,23))WaitFor(()=>!InventoryOpen(panel));
    if(Allowed()&&restore.X>=0&&restore.Y>=0&&restore.X<rect.Right&&restore.Y<rect.Bottom)
     PostMessageW(window,0x200,IntPtr.Zero,new IntPtr(restore.X|(restore.Y<<16)));
   }
   if(active&&Ready()&&InventoryOpen(panel))Status(false,"보충 중단 · 인벤토리를 확인하세요.");
  }
  return true;
 }
 static void PotionTest(){
  int Capacity(int size,int healing,int other=0)=>RefillCount(Enumerable.Range(0,size)
   .Select(i=>i<healing?1:i<healing+other?2:0).ToArray(),p=>p==1?0:99);
  Valid(Capacity(10,3)==7&&Capacity(10,4)==0&&Capacity(15,5)==10&&Capacity(15,6)==0);
  Valid(Capacity(5,1)==4&&Capacity(5,2)==0&&Capacity(10,3,2)==5&&Capacity(10,3,7)==0);
  Valid(Capacity(0,0)==0&&Capacity(25,0)==25);
  int stock=9;
  bool Take(){if(stock==0)return false;stock--;return true;}
  Valid(FillBatch(Capacity(10,3),Take)==7&&stock==2);
  Valid(FillBatch(7,Take)==2&&FillBatch(7,Take)==0);
  Valid(Marshal.SizeOf<KeyboardInput64>()==40);
  string events="";
  bool Shift(bool down){events+=down?"D":"U";return true;}
  Valid(WithShift(Shift,()=>{events+="C";return true;})&&events=="DCU");
  events="";
  Valid(!WithShift(_=>false,()=>{events+="C";return true;})&&events=="");
  Valid(!WithShift(Shift,()=>false)&&events=="DU");
  events="";
  try{WithShift(Shift,()=>throw new OperationCanceledException());}catch(OperationCanceledException){}
  Valid(events=="DU");
  int bottle=123456;
  Valid(Filled(bottle,0,0,new[]{1,0,bottle})&&!Filled(bottle,0,bottle,new[]{0,1})&&
   !Filled(bottle,bottle,0,new[]{0,1})&&!Filled(bottle,0,0,new[]{1,2}));
  Valid(!Low(75,75)&&Low(74.99,75)&&!Low(0,75)&&!Low(double.NaN,75));
  Valid(ObserveLow(60,40)==60&&ObserveLow(60,60)==60&&double.IsPositiveInfinity(ObserveLow(59,60)));
  Valid(double.IsPositiveInfinity(ObserveLow(59,double.PositiveInfinity)));
  int[] types={1,5,6,2,4,0};
  Valid(Best(5,i=>HealingRank(types[i]))==4&&Best(4,i=>HealingRank(types[i]))==3&&Best(2,i=>HealingRank(types[i]))==-1);
  var layout=new byte[128];var data=new byte[16];var bytes=BitConverter.GetBytes(152.0);
  for(int i=0;i<16;i++){
   layout[4*i]=(byte)(15-i);layout[64+4*i]=51;
   data[15-i]=(byte)(51+(bytes[i/2]&((i&1)==0?240:15)));
  }
  Valid(HealthValue(data,layout)==152);
  layout[0]=14;Valid(double.IsNaN(HealthValue(data,layout)));
 }
}

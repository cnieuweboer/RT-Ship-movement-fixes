using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.Utility;
using Kingmaker.UI.PathRenderer;
using Kingmaker.UI.SurfaceCombatHUD;
using Pathfinding;
using UnityEngine;
using Nav=Kingmaker.SpaceCombat.StarshipLogic.Parts.PartStarshipNavigation;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;
using Entry=UnityModManagerNet.UnityModManager.ModEntry;
using Obj=UnityEngine.Object;

namespace LargeShipGridFix {
public static partial class Grid {
    delegate Node Resolve(Nav nav,Node start,IntRect rect,Node cell);
    static Resolve resolve;
    static Entry entry;
    static bool enabled,reported,printed;
    static FieldInfo[] phases;
    static StarshipEntity ship;
    static ShipPathManager manager;
    static IntRect rect;
    static Node last;
    static ShipPath shown;
    static readonly Dictionary<Node,List<Node>> options=new Dictionary<Node,List<Node>>();
    static bool drawing;
    static readonly Dictionary<Node,Node> targets=new Dictionary<Node,Node>();
    static readonly Dictionary<Node,int> directions=new Dictionary<Node,int>();
    static readonly Dictionary<Node,Vector3> centers=new Dictionary<Node,Vector3>();
    static Transform edited;
    static Vector3 oldPosition,oldScale;
    static void Log(string msg){try{entry.Logger.Log(msg);}catch{}}
    static void Fail(Exception ex){if(!reported){reported=true;Log("Display fallback: "+ex.GetBaseException());}}
    static HarmonyMethod Hook(string method){return new HarmonyMethod(typeof(Grid),method);}
    public static bool Load(Entry e){
        entry=e;
        Harmony h=null;
        try{
            CheckGameBuild();
            var t=typeof(ShipPathManager);
            phases=Array.ConvertAll(new[]{"One","Two","Three"},x=>AccessTools.Field(t,"m_MovementAreaPhase"+x+"Nodes")??throw new MissingFieldException(x));
            resolve=(Resolve)Delegate.CreateDelegate(typeof(Resolve),AccessTools.Method(typeof(Nav),"GetNodeInMetagrid"));
            h=new Harmony(e.Info.Id);
            h.Patch(AccessTools.Method(t,"ClearPathMarkersInternal"),prefix:Hook("Reset"));
            h.Patch(AccessTools.Method(t,"SetPathMarkers",new[]{typeof(StarshipEntity),typeof(Pathfinding.Path)}),postfix:Hook("Build"));
            h.Patch(AccessTools.Method(t,"UpdatePathNodeMarkers"),prefix:Hook("Snap"));
            h.Patch(AccessTools.Method(typeof(UnitPathManager),"OnUpdate"),prefix:Hook("Restore"),postfix:Hook("Hover"));
            h.Patch(AccessTools.Method(typeof(UnitPathManager),"OnAreaBeginUnloading"),prefix:Hook("Dispose"));
            settings=MovementSettings.Load<MovementSettings>(e)??new MovementSettings();
            rangeModule=settings.RangeUpgrades;
            InstallRules(h); InstallBroadsideTrace(h); InstallSideTrace(h);
            if(rangeModule)InstallRangeUpgrades(h);
            InstallArrival(h); InstallEscorts(h); InstallSmoothTurns(h); InstallLances(h);
            h.Patch(AccessTools.Method(typeof(AbilityData),"CanTarget",new[]{typeof(TargetWrapper)}),
                postfix:Hook(nameof(FilterDriveExplosion)));
            e.OnGUI=Options;
            e.OnLateUpdate=(mod,dt)=>LateTurnTrace();
            e.OnToggle=Toggle;
            master=true;enabled=settings.LargeShipGrid;
            Log("Ship movement fixes 1.18.6 ready. Escorts="+(escortReady && settings.SeparateEscorts)+" Grid="+enabled+" exploration="+(arrivalReady && settings.ExplorationOvershoot)+" fullHullClearance="+settings.FullHullClearance+" explosionOverlap="+settings.RequireExplosionOverlap+" smoothTurns="+settings.SmoothTurns+" gradualAcceleration="+settings.GradualAcceleration+" fixLanceBeams="+settings.FixLanceBeams+" rangeUpgrades="+rangeModule+" turnDiagnostics="+settings.TurnDiagnostics);return true;
        }catch(Exception ex){
            master=enabled=rules=false;
            Log("Load failed: "+ex);
            // Never leave a partial movement patch running or unpatch other mods.
            try{if(h!=null)h.UnpatchAll(h.Id);}
            catch(Exception cleanup){Log("Patch cleanup failed. Restart the game with this mod disabled. "+cleanup);}
            return false;
        }
    }
    public sealed class MovementSettings:UnityModManagerNet.UnityModManager.ModSettings {
        public bool LargeShipGrid=true;
        public bool SmoothTurns=true;
        public bool GradualAcceleration=false;
        public bool FixLanceBeams=true;
        public bool RangeUpgrades=false;
        public bool TurnDiagnostics=false;
        public bool FullHullClearance=false;
        public bool RequireExplosionOverlap=false;
        public bool ExplorationOvershoot=true;
        public bool SeparateEscorts=true;
        public override void Save(Entry e){Save(this,e);}
    }
    static MovementSettings settings;
    static bool master,arrivalReady,loggedArrival;
    static bool InBattle()=>Game.Instance?.IsSpaceCombat==true;
    // The point-blank attack checks each victim separately before destroying the caster.
    // Torpedoes use the same action, so restrict this to PlasmaDrivesExplosion_Ability.
    const string DriveExplosion="07252cb2b99c4ca8a1394cfe2908344a";
    static void FilterDriveExplosion(AbilityData __instance, TargetWrapper __0, ref bool __result){
        if(!__result || !master || !settings.RequireExplosionOverlap ||
            __instance.Blueprint.AssetGuid!=DriveExplosion || !InBattle() ||
            !(__0?.Entity is StarshipEntity player) || !LargeFlagship(player) ||
            !(__instance.Caster is StarshipEntity source) || !source.IsEnemy(player))return;

        using(var hull=GridAreaHelper.GetOccupiedNodes(player))
        using(var blast=GridAreaHelper.GetOccupiedNodes(source)){
            if(hull.IsEmpty || blast.IsEmpty)return;
            foreach(var cell in blast)
                if(cell!=null && hull.Contains(cell))return;
            __result=false;
        }
    }
    static bool Toggle(Entry e,bool on){
        if(on!=master && settings.LargeShipGrid && InBattle()){Log("Toggle outside space combat.");return false;}
        master=on;
        enabled=master && settings.LargeShipGrid;
        if(!enabled)Disable();
        return true;
    }
    static void Options(Entry e){
        bool locked=InBattle();
        bool old=GUI.enabled;
        bool grid,arrival,full,escorts,overlap,smooth,gradual,lance,trace,range;
        try{
            GUI.enabled=old && !locked;
            grid=GUILayout.Toggle(settings.LargeShipGrid,"Large ship grid fix");
            smooth=GUILayout.Toggle(settings.SmoothTurns,"Smooth ship turns");
            gradual=GUILayout.Toggle(settings.GradualAcceleration,"Gradual ship acceleration and deceleration");
            GUI.enabled=old && !locked && grid;
            full=GUILayout.Toggle(settings.FullHullClearance,"Require full hull clearance at destinations");
            GUI.enabled=old;
            GUILayout.Label("Off uses a 1x2 area for other ships. Terrain always uses the full hull.");
            if(locked)GUILayout.Label("Change grid and movement settings outside space combat.");
            overlap=GUILayout.Toggle(settings.RequireExplosionOverlap,"Require hull overlap for enemy explosion damage");
            GUILayout.Label("Only protects your 2- or 3-cell-wide flagship from adjacent enemy ship explosions.");
            lance=GUILayout.Toggle(settings.FixLanceBeams,"Prevent lance beams from snapping after target destruction");
            GUI.enabled=old && arrivalReady;
            arrival=GUILayout.Toggle(settings.ExplorationOvershoot,"Exploration overshoot fix");
            GUI.enabled=old && escortReady;
            escorts=GUILayout.Toggle(settings.SeparateEscorts,"Prevent overlapping escort spawns");
            GUI.enabled=old;
            GUILayout.Label("Applies to new colony escort spawns only.");
            if(!arrivalReady)GUILayout.Label("Exploration hook unavailable. See GameLogFull.txt.");

            GUILayout.Space(12f);
            range=GUILayout.Toggle(settings.RangeUpgrades,"Second Strafe and Shallow Jump upgrades (restart required)");
            GUILayout.Label("All flagship sizes. Attune again for one extra Strafe cell or two extra Shallow Jump cells.");
            if(range!=rangeModule)GUILayout.Label("Restart the game to apply this change.");
            GUILayout.Space(12f);
            GUILayout.BeginVertical(GUI.skin.box);
            try{
                GUILayout.Label("Troubleshooting");
                if(rangeModule)RangeTestOptions();
                trace=GUILayout.Toggle(settings.TurnDiagnostics,"Turn, Strafe and lance animation diagnostics (development)");
                if(trace)GUILayout.Label("Records turns and Strafe in TurnDiagnostics.log and lance endpoints in GameLogFull.txt.");
            }finally{GUILayout.EndVertical();}
        }finally{GUI.enabled=old;}
        if(locked){grid=settings.LargeShipGrid;smooth=settings.SmoothTurns;gradual=settings.GradualAcceleration;}
        if(locked || !grid)full=settings.FullHullClearance;
        if(range==settings.RangeUpgrades && lance==settings.FixLanceBeams && gradual==settings.GradualAcceleration && trace==settings.TurnDiagnostics && smooth==settings.SmoothTurns && overlap==settings.RequireExplosionOverlap && escorts==settings.SeparateEscorts && grid==settings.LargeShipGrid && arrival==settings.ExplorationOvershoot && full==settings.FullHullClearance)return;
        settings.RangeUpgrades=range;
        if(!trace)turnTrace=null;
        settings.FixLanceBeams=lance;
        settings.TurnDiagnostics=trace;
        settings.SmoothTurns=smooth;
        settings.GradualAcceleration=gradual;
        settings.RequireExplosionOverlap=overlap;
        settings.FullHullClearance=full;
        settings.LargeShipGrid=grid;
        settings.ExplorationOvershoot=arrival;
        settings.SeparateEscorts=escorts;
        bool was=enabled;
        enabled=master && grid;
        if(was && !enabled)Disable();
        settings.Save(e);
        Log("Settings saved: escorts="+escorts+" grid="+grid+" exploration="+arrival+" fullHullClearance="+full+" explosionOverlap="+overlap+" smoothTurns="+smooth+" gradualAcceleration="+gradual+" fixLanceBeams="+lance+" rangeUpgradesNextStart="+range+" turnDiagnostics="+trace);
    }
    static void InstallArrival(Harmony h){
        h.Patch(AccessTools.Method(typeof(Kingmaker.View.UnitMovementAgentStarSystem),"MoveInternal",
            new[]{typeof(Vector3),typeof(Vector3),typeof(float)}),postfix:Hook("ClampArrival"));
        arrivalReady=true;
    }
    // Only shorten a step which reaches the last waypoint along the current
    // course. Leave the movement agent to detect arrival and handle landing.
    public static void ClampArrival(Kingmaker.View.UnitMovementAgentStarSystem __instance,
                                    Vector3 __0,ref Vector3 __result){
        if(!master || !arrivalReady || !settings.ExplorationOvershoot)return;
        try{
            var lobby=Kingmaker.Networking.PhotonManager.Lobby;
            if(lobby!=null && lobby.IsPlaying)return;
            var path=__instance.Path?.vectorPath;
            if(path==null || path.Count<2)return;
            var goal=path[path.Count-1];
            var waypoint=__instance.NextWaypoint;
            if(waypoint.x!=goal.x || waypoint.y!=goal.z)return;
            float dx=goal.x-__0.x,dz=goal.z-__0.z;
            float sx=__result.x-__0.x,sz=__result.z-__0.z;
            float sq=dx*dx+dz*dz;
            float dot=dx*sx+dz*sz;
            if(dot<=0 || dot<sq || dot*dot<0.9999f*sq*(sx*sx+sz*sz))return;
            __result.x=goal.x;__result.z=goal.z;
            if(!loggedArrival){loggedArrival=true;Log("Exploration: final step clamped to destination.");}
        }catch(Exception ex){arrivalReady=false;Log("Exploration disabled: "+ex.Message);}
    }
    static List<Node> Phase(int index){return (List<Node>)phases[index].GetValue(manager);}
    static void Disable(){
        try{if(manager && ship!=null && CombatHUDRenderer.Instance!=null)
            CombatHUDRenderer.Instance.SetSpaceCombatMovementArea(Phase(0),Phase(1),Phase(2));
        }catch(Exception ex){Fail(ex);}
        Dispose();
    }
    public static void Restore(){
        if(edited){edited.position=oldPosition;edited.localScale=oldScale;}
        edited=null;
    }
    public static void Reset(){
        Restore();Hide();ship=null;manager=null;
        shown=null;options.Clear();turns.Clear();pending=null;targets.Clear();directions.Clear();centers.Clear();
    }
    public static void Dispose(){
        FinishStrafeTrace("unload");FinishTurnTrace("unload");smoothTurn=null;accelerationMove=null;Reset();spent=null;ClearPreview(); ClearBroadsideTrace();
        foreach(var line in pool)if(line)Obj.Destroy(line.gameObject);
        pool.Clear();if(ink)Obj.Destroy(ink);ink=null;
    }
    // The path anchor is a rotation pivot. Split the real occupied cells along the
    // final heading, so both the forward rows and the lateral offset rotate with it.
    static bool ExtraLarge(IntRect r)=>r.Width==3 && r.Height==6;
    static bool LongHull(IntRect r)=>ExtraLarge(r) || (r.Width==2 && r.Height==4);
    static Vector3 AddBow(Node anchor,int dir){return Bow(anchor,dir,rect,true);}
    static Vector3 Bow(Node anchor,int dir,IntRect rect,bool register,Node source=null,Action<Node> paint=null){
        var next=anchor.GetNeighbourAlongDirection(dir,false);
        int dx=next!=null?next.XCoordinateInGrid-anchor.XCoordinateInGrid:0;
        int dz=next!=null?next.ZCoordinateInGrid-anchor.ZCoordinateInGrid:0;
        if(dx==0 && dz==0){
            int[] xs={0,1,0,-1,1,1,-1,-1},zs={-1,0,1,0,-1,1,1,-1};
            dx=xs[dir];dz=zs[dir];
        }
        var hull=new List<Node>(12);int min=int.MaxValue,max=int.MinValue;
        foreach(var n in GridAreaHelper.GetNodes(anchor,rect,dir)){
            if(n==null || hull.Contains(n))continue;
            int k=n.XCoordinateInGrid*dx+n.ZCoordinateInGrid*dz;
            min=Math.Min(min,k);max=Math.Max(max,k);hull.Add(n);
        }
        int count=0;var sum=Vector3.zero;
        foreach(var n in hull){
            int k=n.XCoordinateInGrid*dx+n.ZCoordinateInGrid*dz;
            if(rect.Height>rect.Width && 2*k<=min+max)continue;
            if(register){
                if(!options.TryGetValue(n,out var group))options[n]=group=new List<Node>(4);
                group.Add(source??anchor);
            }
            paint?.Invoke(n);
            sum+=n.Vector3Position;count++;
        }
        if(count==0)throw new InvalidOperationException("No bow cells for direction "+dir);
        return sum/count;
    }
    public static void Build(ShipPathManager __instance,StarshipEntity __0,Pathfinding.Path __1){
        try{
            if(!enabled || !(__1 is ShipPath path) || __0==null || !__0.IsDirectlyControllable ||
               !Game.Instance.IsSpaceCombat || __0!=Game.Instance.Player.PlayerShip)return;
            rect=__0.SizeRect;
            int w=rect.Width;
            if(w<2 || w>3 || path.Result==null)return;
            var start=AstarPath.active.GetNearest(__0.Position).node as Node;
            if(start==null || !(start.Graph is CustomGridGraph graph))return;
            manager=__instance;ship=__0;
            bool fine=Fine(path);shown=path;
            bool heading=fine && HeadingActive(ship,path);
            var expanded=new List<Node>[3];
            for(int i=0;i<3;i++){
                var list=expanded[i]=new List<Node>();
                foreach(Node anchor in Phase(i)){
                    if(anchor==null || directions.ContainsKey(anchor) || !path.Result.TryGetValue(anchor,out var cell) || !cell.CanStand)continue;
                    if(fine){
                        if(w==2 || ExtraLarge(rect)){
                            if(heading){
                                var plan=HeadingTurn(ship,path,anchor,cell.Direction);
                                if(plan!=null)turns.Add(anchor,plan);
                                centers.Add(anchor,Bow(plan?.end??anchor,cell.Direction,rect,true,anchor));
                            }else centers.Add(anchor,AddBow(anchor,cell.Direction));
                        }else{
                            targets.Add(anchor,anchor);list.Add(anchor);
                            var origin=anchor.Vector3Position;
                            centers.Add(anchor,origin+Axis(graph,anchor,1,0)*(rect.xmin+(w-1)*.5f)+Axis(graph,anchor,0,1)*(rect.ymin+(w-1)*.5f));
                        }
                        directions.Add(anchor,cell.Direction);continue;
                    }
                    var sum=Vector3.zero;int count=0;
                    for(int x=0;x<w;x++)for(int z=0;z<w;z++){
                        Node n=graph.GetNode(anchor.XCoordinateInGrid+rect.xmin+x,anchor.ZCoordinateInGrid+rect.ymin+z);
                        if(n==null || targets.ContainsKey(n) || resolve(ship.Navigation,start,rect,n)!=anchor)continue;
                        targets.Add(n,anchor);list.Add(n);sum+=n.Vector3Position;count++;
                    }
                    if(count==0)throw new InvalidOperationException("Movement cell did not map to its destination");
                    centers.Add(anchor,sum/count);directions.Add(anchor,cell.Direction);
                }
            }
            if(options.Count!=0){
                if(!heading && fine && LongHull(rect))AddTurnChoices(path,start);
                var colors=new Dictionary<Node,int>();
                for(int i=0;i<3;i++)foreach(var a in Phase(i))if(a!=null && centers.ContainsKey(a))colors[a]=i;
                foreach(var turn in turns)colors[turn.Key]=colors[turn.Value.source];
                if(!heading && fine && rect.Width==2 && rect.Height==4)TrimQuarterTurns(start);
                foreach(var pair in options){
                    var n=pair.Key;
                    var a=Closest(pair.Value,n.Vector3Position,start.Vector3Position);
                    targets.Add(n,a);expanded[colors[a]].Add(n);
                }
            }
            if(targets.Count==0){Reset();return;}
            // Supply display copies only. Never change path.Result or the original phase lists.
            CombatHUDRenderer.Instance.SetSpaceCombatMovementArea(expanded[0],expanded[1],expanded[2]);
            if(options.Count!=0){
                var forward=ship.Forward;forward.y=0;forward=forward.normalized;
                var side=Vector3.Cross(Vector3.up,forward);
                float left=0,right=0,unit=Axis(graph,start,1,0).magnitude;
                foreach(var a in centers.Keys){
                    var end=turns.TryGetValue(a,out var destination)?destination.end:a;
                    var delta=end.Vector3Position-start.Vector3Position;
                    float offset=(delta.x*side.x+delta.z*side.z)/unit;
                    left=Math.Max(left,-offset);right=Math.Max(right,offset);
                }
                Log("Anchor reach in cells including terrain and occupants: left="+left.ToString("0.##")+" right="+right.ToString("0.##"));
            }
            Log((heading?"New Heading shifted="+turns.Count+" ":"")+"Step "+(fine?1:w)+" grid "+w+"x"+rect.Height+": "+directions.Count+" destinations, "+targets.Count+" highlighted tiles.");
        }catch(Exception ex){Reset();Fail(ex);}
    }
    static bool Moving(){
        var g=Game.Instance;
        return enabled && ship!=null && manager && g!=null && g.IsSpaceCombat && !g.IsUnloading &&
            g.TurnController.CurrentUnit==ship && g.CursorController.SelectedAbility==null && !ship.IsDisposed;
    }
    static float Dist(Vector3 p,Vector3 c){
        float x=p.x-c.x,z=p.z-c.z;return x*x+z*z;
    }
    static Node Closest(List<Node> group,Vector3 p,Vector3 start){
        Node best=null;float score=float.MaxValue,tie=float.MaxValue;
        foreach(var a in group){
            float d=Dist(p,centers[a]),t=Dist(a.Vector3Position,start);
            if(d<score-.0001f || (Math.Abs(d-score)<=.0001f && t<tie)){
                best=a;score=d;tie=t;
            }
        }
        return best;
    }
    static Node Pick(Node raw,Vector3 pos){
        if(raw==null)return null;
        if(options.TryGetValue(raw,out var group))return Closest(group,pos,ship.Position);
        return targets.TryGetValue(raw,out var a)?a:null;
    }
    public static Node Click(Node original,Vector3 pos){
        try{
            if(options.Count!=0 && Moving()){
                if(ship.Navigation.ReachableTiles!=shown)return null;
                var raw=AstarPath.active.GetNearest(pos).node as Node;
                var a=Pick(raw,pos);
                pending=null;
                if(a!=null && turns.TryGetValue(a,out var plan)){
                    if(spent==ship.Navigation || !Validate(plan))return null;
                    pending=plan;
                    return plan.source;
                }
                if(a!=null && shown.Result.TryGetValue(a,out var cell) && cell.CanStand){
                    Log("Picked bow "+raw.CoordinatesInGrid+" anchor="+a.CoordinatesInGrid+" direction="+cell.Direction);
                    return a;
                }
                return null;
            }
        }catch(Exception e){Fail(e);}
        return original;
    }
    public static bool Snap(ref Node __0){
        if(options.Count!=0)return false;
        try{if(!drawing && __0!=null && Moving() && Game.Instance.ClickEventsController!=null){
            var p=Game.Instance.ClickEventsController.WorldPosition;
            __0=Pick(__0,p)??__0;
        }}catch(Exception ex){Fail(ex);}
        return true;
    }
    public static void Hover(PointerCellDecal ___m_CreatedPointerCellDecal){
        try{
            var decal=___m_CreatedPointerCellDecal; TraceMarker(decal);
            if(!decal || !decal.gameObject.activeInHierarchy || Game.Instance?.ClickEventsController==null){Hide();return;}
            var pos=Game.Instance.ClickEventsController.WorldPosition;
            if(!Moving()){
                Hide();
                if(SwingHover(pos,out var point,out int width))ResizePointer(decal,point,width);
                return;
            }
            var raw=AstarPath.active.GetNearest(pos).node as Node;
            var a=Pick(raw,pos);if(a==null){Hide();return;}
            ResizePointer(decal,centers[a],rect.Width);
            if(last==a)return;
            Hide();last=a;
            if(options.Count==0){drawing=true;try{manager.UpdatePathNodeMarkers(a);}finally{drawing=false;}}
            Draw(a,directions[a],decal.gameObject.layer);
        }catch(Exception ex){Hide();Fail(ex);}
    }
    static void ResizePointer(PointerCellDecal decal,Vector3 center,int width){
        edited=decal.transform;oldPosition=edited.position;oldScale=edited.localScale;
        center.y=oldPosition.y;
        edited.position=center;edited.localScale=new Vector3(1.35f*width,oldScale.y,1.35f*width);
    }
    static Material ink;
    static readonly List<LineRenderer> pool=new List<LineRenderer>();
    static int used;
    static void Hide(){
        if(last==null && used==0)return;
        for(int i=0;i<used;i++)if(pool[i])pool[i].enabled=false;
        used=0;last=null;
    }
    static void Stroke(int layer,float width,Color color,params Vector3[] points){
        if(!ink){
            var shader=Shader.Find("Sprites/Default")??Shader.Find("UI/Default")??Shader.Find("Hidden/Internal-Colored");
            if(!shader)throw new InvalidOperationException("No outline shader available");
            ink=new Material(shader){hideFlags=HideFlags.HideAndDontSave,renderQueue=3100};
        }
        if(used==pool.Count)pool.Add(null);
        var l=pool[used];
        if(!l){
            var go=new GameObject("Large ship grid fix - preview"){hideFlags=HideFlags.HideAndDontSave};
            l=pool[used]=go.AddComponent<LineRenderer>();
            l.useWorldSpace=true;l.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            l.receiveShadows=false;l.numCapVertices=3;l.numCornerVertices=3;
        }
        used++;l.gameObject.layer=layer;l.sharedMaterial=ink;l.startColor=l.endColor=color;
        l.startWidth=l.endWidth=width;l.positionCount=points.Length;l.SetPositions(points);l.enabled=true;
    }
    static Vector3 Axis(CustomGridGraph g,Node a,int dx,int dz){
        int x=a.XCoordinateInGrid,z=a.ZCoordinateInGrid;
        var n=g.GetNode(x+dx,z+dz);
        var v=n!=null?n.Vector3Position-a.Vector3Position:a.Vector3Position-g.GetNode(x-dx,z-dz).Vector3Position;
        v.y=0;return v;
    }
    static long Key(int x,int z){return ((long)x<<32)|(uint)z;}
    static void Draw(Node a,int dir,int layer){
        if(dir<0 || dir>7)return;
        var source=a;
        if(turns.TryGetValue(source,out var plan))a=plan.end;
        var graph=(CustomGridGraph)a.Graph;
        var u=Axis(graph,a,1,0);var v=Axis(graph,a,0,1);
        float step=u.magnitude;
        var lift=Vector3.up*(step*0.075f);
        var cells=new List<Node>();var occupied=new HashSet<long>();
        foreach(var n in GridAreaHelper.GetNodes(a,rect,dir)){
            if(n!=null && occupied.Add(Key(n.XCoordinateInGrid,n.ZCoordinateInGrid)))cells.Add(n);
        }
        var edge=new Color(0.35f,1f,0.82f,1f);
        foreach(var n in cells){
            int x=n.XCoordinateInGrid,z=n.ZCoordinateInGrid;
            var c=n.Vector3Position+lift;
            for(int k=-1;k<=1;k+=2){
                if(!occupied.Contains(Key(x+k,z)))Stroke(layer,step*.045f,edge,c+u*(k*.5f)-v*.5f,c+u*(k*.5f)+v*.5f);
                if(!occupied.Contains(Key(x,z+k)))Stroke(layer,step*.045f,edge,c+v*(k*.5f)-u*.5f,c+v*(k*.5f)+u*.5f);
            }
        }
        var next=a.GetNeighbourAlongDirection(dir,false);
        if(next!=null){
            var f=next.Vector3Position-a.Vector3Position;f.y=0;f=f.normalized*step;
            var right=Vector3.Cross(Vector3.up,f);
            var p=centers[source]+lift*1.5f;
            Stroke(layer,step*.08f,new Color(1f,.83f,.34f,1f),p-right*.38f-f*.12f,p+f*.32f,p+right*.38f-f*.12f);
        }
        if(!printed){Log("Preview: "+cells.Count+" occupied cells, direction "+dir+", shader="+(ink?ink.shader.name:"none"));printed=true;}
    }
}
}






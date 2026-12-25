using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints.Root;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.Utility;
using Pathfinding;
using UnityEngine;
using Warhammer.SpaceCombat.StarshipLogic.Abilities;
using Jump=Kingmaker.UnitLogic.Mechanics.Actions.AbilityCustomStarshipShallowJump;
using Swing=Warhammer.SpaceCombat.StarshipLogic.Abilities.AbilityCustomStarshipSwingRun;
using Strafe=Warhammer.SpaceCombat.StarshipLogic.Abilities.AbilityCustomStarshipStrafe;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;
using Tiles=System.Collections.Generic.Dictionary<Pathfinding.GraphNode,Warhammer.SpaceCombat.StarshipLogic.Abilities.CustomPathNode>;

namespace LargeShipGridFix {
public static partial class Grid {
    static bool swingReady,strafeReady,jumpReady;
    static FieldInfo upgraded,passMarker,finalMarker,bulking,strafeMarker;
    static MethodInfo fly;
    static MethodInfo nativeStops;
    static bool WideMove(StarshipEntity s)=>Eligible(s) && LongHull(s.SizeRect) && Game.Instance.IsSpaceCombat;
    static MethodInfo Delivery(Type t,int id){
        var it=t.GetNestedType("<Deliver>d__"+id,BindingFlags.NonPublic);
        return AccessTools.Method(it,"MoveNext")??throw new MissingMethodException(t.Name);
    }
    static void InstallManeuvers(Harmony h){
        headingAngles=LineField(typeof(ShipPath),"TurnAngles");
        headingDirection=LineField(typeof(ShipPath),"Direction");
        h.Patch(AccessTools.Method(typeof(Kingmaker.UnitLogic.Mechanics.Actions.AbilityCustomStarshipNewHeading),"GetCustomPath"),postfix:Hook("HeadingDisplay"));
        headingReady=true;

        upgraded=LineField(typeof(Swing),"IsUpgraded");
        passMarker=LineField(typeof(Swing),"PassThroughMarker");
        finalMarker=LineField(typeof(Swing),"FinalNodeMarker");
        fly=AccessTools.Method(typeof(Swing),"CalcFlyDistance")??throw new MissingMethodException("CalcFlyDistance");
        nativeStops=AccessTools.Method(typeof(Swing),"GetTargetNodes")??throw new MissingMethodException("GetTargetNodes");
        h.Patch(AccessTools.Method(typeof(Swing),"Deliver"),prefix:Hook("SquareSwingDelivery"));
        h.Patch(Delivery(typeof(Swing),7),transpiler:Hook("SwingIL"));
        h.Patch(AccessTools.Method(typeof(Swing),"GetCustomPath"),prefix:Hook("SwingDisplay"));
        h.Patch(AccessTools.Method(typeof(Swing),"IsTargetRestrictionPassed"),prefix:Hook("SwingTarget"));
        h.Patch(AccessTools.Method(typeof(Swing),"IsCasterRestrictionPassed"),prefix:Hook("SwingAvailable"));
        swingReady=true;

        bulking=LineField(typeof(Strafe),"AllowBulking");
        strafeMarker=LineField(typeof(Strafe),"NodeMarker");
        h.Patch(Delivery(typeof(Strafe),8),transpiler:Hook("StrafeIL"));
        h.Patch(AccessTools.Method(typeof(Strafe),"GetCustomPath"),prefix:Hook("StrafeDisplay"));
        strafeReady=true;

        jumpOwner=LineField(typeof(UnitPredictionManager),"m_PathUnitEntity");
        jumpPath=LineField(typeof(UnitPredictionManager),"m_UnitPath");
        h.Patch(Delivery(typeof(Jump),8),transpiler:Hook("JumpIL"));
        h.Patch(AccessTools.Method(typeof(Jump),"GetJumpData"),transpiler:Hook("JumpStrideIL"));
        h.Patch(AccessTools.Method(typeof(Jump),"GetCustomPath"),prefix:Hook("JumpOrigin"),postfix:Hook("JumpDisplay"));
        jumpReady=true;

        h.Patch(AccessTools.Method(typeof(Kingmaker.UI.PathRenderer.UnitPathManager),"HandleAbilityTargetHover"),
                transpiler:Hook("JumpHoverIL"));

        Log("Maneuvers Swing="+swingReady+" Strafe="+strafeReady+" Jump="+jumpReady+" NewHeading="+headingReady);
    }
    static FieldInfo headingAngles,headingDirection;
    static bool headingReady,loggedHeading;
    // The preview resets the navigation override before returning, but the
    // calculated path retains the angles it actually used.
    static bool HeadingActive(StarshipEntity s,ShipPath path){
        return headingReady && WideMove(s) && path!=null && Fine(path) &&
            headingAngles.GetValue(path) is Array angles && angles.Length>0 &&
            Convert.ToInt32(angles.GetValue(0))==1; // ShipPath.TurnAngleType.Turn90
    }
    // Keep the native source as the click/cost key. Move the bow and route
    // together instead of removing the tightest row of starboard stops.
    static Turn HeadingTurn(StarshipEntity s,ShipPath path,Node source,int dir){
        if(spent==s.Navigation || dir<0 || dir>7)return null;
        int f=(int)headingDirection.GetValue(path);
        if(f<0 || f>7 || dir==f)return null;
        int side=Math.Sign(X[dir]*Z[f]-Z[dir]*X[f]);
        if(side==0)return null;
        int shift=ExtraLarge(s.SizeRect)?Dir(side*Z[f],-side*X[f]):MirrorStep(f,dir,true);
        if(shift<0)return null;
        return Plan(path,path.startNode,source,f,dir,shift,s);
    }
    public static void HeadingDisplay(StarshipEntity __0,ref Tiles __result){
        if(__result==null || __0==null || !headingReady)return;
        try{
            var path=__0.Navigation.ReachableTiles;
            if(!HeadingActive(__0,path) || path.Result==null || path.startNode==null)return;
            var map=new Tiles();
            foreach(var pair in path.Result){
                var source=pair.Key as Node;
                if(source==null || source==path.startNode || !pair.Value.CanStand)continue;
                int dir=pair.Value.Direction;
                var plan=HeadingTurn(__0,path,source,dir);
                Bow(plan?.end??source,dir,__0.SizeRect,false,null,n=>{
                    if(!map.ContainsKey(n))Paint(map,n,dir,null);
                });
            }
            __result=map;
            if(!loggedHeading){
                Log("New Heading preview "+__0.SizeRect.Width+"x"+__0.SizeRect.Height+" tiles="+map.Count);
                loggedHeading=true;
            }
        }catch(Exception e){Fail(e);}
    }
    static Node At(Vector3 p)=>AstarPath.active.GetNearest(p).node as Node;
    static HashSet<Node> HullAt(StarshipEntity s,Node n,int d){
        var cells=new HashSet<Node>();
        if(n!=null)foreach(var x in GridAreaHelper.GetNodes(n,s.SizeRect,d))if(x!=null)cells.Add(x);
        return cells;
    }
    static HashSet<Node> Entered(StarshipEntity s,Node before,Node after,int d){
        var cells=HullAt(s,after,d);
        cells.ExceptWith(HullAt(s,before,d));
        return cells;
    }
    static void Paint(Tiles map,Node n,int d,GameObject marker){
        map[n]=new CustomPathNode{Node=n,Direction=d,Marker=marker};
    }
    static int SideOf(int d,int sign)=>Dir(sign*Z[d],-sign*X[d]);
    static int Back(int d)=>Dir(-X[d],-Z[d]);
    sealed class Landing {
        internal Node stop,runEnd;
        internal int facing;
        internal int? approach;
        internal StarshipEntity hit;
    }
    // The target marker covers the bow square, including on diagonal headings.
    // Only the newly exposed part selects a lateral step. Collision checks still
    // use every newly occupied hull cell, including the stern.
    static bool InBowBox(Node tile,int x,int z,int width){
        int i=tile.XCoordinateInGrid-x,j=tile.ZCoordinateInGrid-z;
        return i>=0 && i<width && j>=0 && j<width;
    }
    static Dictionary<Node,Landing> SideChoices(StarshipEntity s,Node start,int d,Strafe ability){
        var choices=new Dictionary<Node,Landing>();
        bool bash=(bool)bulking.GetValue(ability);
        int limit=rangeModule?StrafeLimit(2,ability,s):2;
        for(int side=-1;side<=1;side+=2){
            var n=start;
            for(int step=1;step<=limit && n!=null;step++){
                var next=n.GetNeighbourAlongDirection(SideOf(d,side),true);
                if(next==null)break;
                var strip=Entered(s,n,next,d);
                var move=new Landing{stop=next,facing=d};
                if(!s.Navigation.CanStand(next,d)){
                    if(!bash || !GridAreaHelper.IsFootprintWalkable(next,s.SizeRect,d))break;
                    float best=float.MaxValue;
                    bool blocked=false;
                    foreach(var x in strip)foreach(var unit in x.GetAllUnits()??Array.Empty<BaseUnitEntity>()){
                        if(unit==null || unit==s ||
                            (unit is StarshipEntity soft && soft.IsSoftUnit))continue;
                        if(!(unit is StarshipEntity other) || !other.IsEnemy(s)){blocked=true;break;}
                        float dist=Dist(x.Vector3Position,next.Vector3Position);
                        if(dist<best){best=dist;move.hit=other;}
                    }
                    if(blocked || move.hit==null)break;
                }
                SwingBox(s,move,out int bx,out int bz);
                foreach(var x in strip)if(InBowBox(x,bx,bz,s.SizeRect.Width))choices[x]=move;
                if(move.hit!=null)break;
                n=next;
            }
        }
        return choices;
    }
    public static bool StrafeDisplay(Strafe __instance,StarshipEntity __0,Vector3 __1,Vector3 __2,ref Tiles __result){
        if(!strafeReady || !WideMove(__0))return true;
        __result=new Tiles();
        try{
            int d=CustomGraphHelper.GuessDirection(__2);
            var marker=(GameObject)strafeMarker.GetValue(__instance);
            foreach(var pair in SideChoices(__0,At(__1),d,__instance))
                Paint(__result,pair.Key,d,marker);
        }catch(Exception e){Fail(e);__result.Clear();}
        return false;
    }
    public static bool StrafePick(Strafe ability,StarshipEntity s,ref Node clicked,out StarshipEntity hit){
        hit=null;
        if(!strafeReady || !WideMove(s))return true;
        try{
            int d=CustomGraphHelper.GuessDirection(s.Forward);
            if(clicked==null || !SideChoices(s,At(s.Position),d,ability).TryGetValue(clicked,out var move))return false;
            clicked=move.stop;hit=move.hit;
            Log("Strafe destination="+clicked.CoordinatesInGrid+" contact="+(hit!=null));
            return true;
        }catch(Exception e){Fail(e);return false;}
    }

    // Keep the original jump budget, diagonal rounding, random landing, and
    // damage rolls. Normalize only the distance between successive candidates.
    public static int JumpStep(int width,StarshipEntity s)=>jumpReady && WideMove(s)?1:width;
    // The active path belongs to the first-click prediction. HandlePathRemoved
    // releases it, so no mod state survives cancellation or a change of unit.
    static FieldInfo jumpOwner,jumpPath;
    static bool loggedJumpPreview,loggedJumpHover;
    static List<Vector3> PlannedRoute(StarshipEntity ship){
        var manager=UnitPredictionManager.Instance;
        if(manager==null || !ReferenceEquals(jumpOwner?.GetValue(manager),ship))return null;
        return (jumpPath?.GetValue(manager) as Pathfinding.Path)?.vectorPath;
    }
    public static bool KeepJumpRoute(AbilityData ability){
        try{
            if(!jumpReady || ability==null || ability.Blueprint==null ||
               !(ability.Caster is StarshipEntity ship) || ship.IsDisposed ||
               (!WideMove(ship) && !SquareSwing(ship)))return false;
            foreach(var component in ability.Blueprint.ComponentsArray){
                if(!(component is Jump))continue;
                var route=PlannedRoute(ship);
                if(route==null || route.Count<2)return false;
                if(!loggedJumpHover){
                    loggedJumpHover=true;
                    Log("Shallow Jump hover kept movement prediction at "+route[route.Count-1]);
                }
                return true;
            }
        }catch(Exception e){Fail(e);}
        return false;
    }
    // Personal abilities normally clear all predictions on pointer enter.
    // Keep the native hover flag, cancellation token and pointer exit redraw.
    public static IEnumerable<CodeInstruction> JumpHoverIL(IEnumerable<CodeInstruction> instructions,ILGenerator generator){
        var code=new List<CodeInstruction>(instructions);
        int i=code.FindIndex(c=>c.opcode==OpCodes.Call && c.operand is MethodInfo m &&
            m.DeclaringType.Name=="UnitHelper" && m.Name=="ClearPrediction");
        if(i<3 || code[i-1].opcode!=OpCodes.Ldnull || code[i-3].opcode!=OpCodes.Ldarg_2 ||
           (code[i-2].opcode!=OpCodes.Brfalse_S && code[i-2].opcode!=OpCodes.Brfalse) ||
           i+1>=code.Count || code[i+1].opcode!=OpCodes.Ret)
            throw new InvalidOperationException("Unexpected personal ability hover sequence");
        var done=generator.DefineLabel();
        code[i+1].labels.Add(done);
        code.InsertRange(i-1,new[]{new CodeInstruction(OpCodes.Ldarg_1),CallMove("KeepJumpRoute"),
                                  new CodeInstruction(OpCodes.Brtrue,done)});
        return code;
    }
    public static void JumpOrigin(StarshipEntity __0,ref Vector3 __1,ref Vector3 __2){
        if(!jumpReady || __0==null || (!WideMove(__0) && !SquareSwing(__0)))return;
        try{
            var points=PlannedRoute(__0);
            if(points==null || points.Count<2)return;
            var end=points[points.Count-1];
            var delta=end-points[points.Count-2];
            delta.y=0;
            if(delta.x==0 && delta.z==0)return;
            var facing=delta.normalized;
            if(!loggedJumpPreview){
                loggedJumpPreview=true;
                Log("Shallow Jump preview origin="+__1+" planned="+end+" facing="+facing);
            }
            __1=end;
            __2=facing;
        }catch(Exception e){Fail(e);}
    }
    public static void JumpDisplay(StarshipEntity __0,ref Tiles __result){
        if(!jumpReady || !WideMove(__0) || __result==null)return;
        try{
            var map=new Tiles();
            foreach(var p in __result.Values){
                var n=(Node)p.Node;
                if(n==null || !(n.Graph is CustomGridGraph graph))continue;
                SwingBox(__0,new Landing{stop=n,facing=p.Direction},out int bx,out int bz);
                int w=__0.SizeRect.Width;
                for(int i=0;i<w;i++)for(int j=0;j<w;j++){
                    var cell=graph.GetNode(bx+i,bz+j);
                    if(cell!=null)Paint(map,cell,p.Direction,p.Marker);
                }
            }
            __result=map;
        }catch(Exception e){Fail(e);}
    }
    public static void JumpSweep(StarshipEntity s,Vector3 exit,HashSet<StarshipEntity> units){
        if(!jumpReady || !WideMove(s) || units==null)return;
        units.Clear();
        try{
            int d=CustomGraphHelper.GuessDirection(s.Forward);
            var start=At(s.Position);var end=At(exit);
            if(start==null || end==null)return;
            int steps=Math.Max(Math.Abs(end.XCoordinateInGrid-start.XCoordinateInGrid),Math.Abs(end.ZCoordinateInGrid-start.ZCoordinateInGrid));
            var swept=new HashSet<Node>();var n=start;
            for(int i=0;i<steps;i++){
                n=n.GetNeighbourAlongDirection(d,false);
                if(n==null)return;
                swept.UnionWith(HullAt(s,n,d));
            }
            if(n!=end)return;
            swept.ExceptWith(HullAt(s,start,d));
            swept.ExceptWith(HullAt(s,end,d));
            foreach(var cell in swept)
                foreach(var u in cell.GetAllUnits()??Array.Empty<BaseUnitEntity>())
                    if(u is StarshipEntity other && other!=s && !other.IsSoftUnit)units.Add(other);
            Log("Shallow Jump distance="+steps+" crossed="+units.Count);
        }catch(Exception e){units.Clear();Fail(e);}
    }
    // Keep the forward path independent of the pivot used after the flip.
    // On square headings the 2x4 pivot changes sides on reversal. Diagonal
    // starts instead need compensation on the cardinal upgraded exit.
    static readonly ConditionalWeakTable<object,Landing> swings=new ConditionalWeakTable<object,Landing>();
    static Dictionary<Node,Landing> SwingChoices(StarshipEntity s,Node start,int d,int distance,bool extra,Tiles map,GameObject pass,GameObject finish){
        var choices=new Dictionary<Node,Landing>();
        if(start==null || distance<0)return choices;
        var end=start;int cost=0;
        for(int i=1;;i++){
            cost+=d>=4 && i%2==0?2:1;
            if(cost>distance)break;
            var next=end.GetNeighbourAlongDirection(d,true);
            if(next==null){map?.Clear();return choices;}
            if(map!=null)foreach(var x in Entered(s,end,next,d))Paint(map,x,d,pass);
            end=next;
        }
        int right=SideOf(d,1);
        for(int side=extra?-1:0;side<=(extra?1:0);side++){
            int heading=side==0?Back(d):Dir(Math.Sign(side*X[right]-X[d]),Math.Sign(side*Z[right]-Z[d]));
            Node stop=side==0?end:end.GetNeighbourAlongDirection(SideOf(d,side),true);
            if(stop==null)continue;
            if(s.SizeRect.Width==2){
                if(d<4 && side>=0)stop=stop.GetNeighbourAlongDirection(right,true);
                else if(d>=4 && side>0)stop=stop.GetNeighbourAlongDirection(SideOf(heading,-1),true);
            }
            if(stop==null || !s.Navigation.CanStand(stop,heading))continue;
            choices[stop]=new Landing{stop=stop,runEnd=end,facing=heading,approach=side==0?(int?)d:null};
            if(map!=null)Paint(map,stop,heading,finish);
        }
        if(choices.Count==0)map?.Clear();
        return choices;
    }
    static bool SquareSwing(StarshipEntity s)=>s.SizeRect.Width==2 && s.SizeRect.Height==2 &&
        Eligible(s) && Game.Instance.IsSpaceCombat;
    static Dictionary<Node,Landing> SwingPlan(Swing ability,StarshipEntity s,Vector3 position,Vector3 forward,Tiles map=null){
        if(SquareSwing(s)){
            // The native square ship already has correct endpoints. Preserve their order and orientation logic.
            var stops=(Node[])nativeStops.Invoke(ability,new object[]{s,position,forward,null});
            var choices=new Dictionary<Node,Landing>();
            if(stops!=null)foreach(var n in stops)if(n!=null)choices[n]=new Landing{stop=n};
            return choices;
        }
        int distance=(int)fly.Invoke(ability,new object[]{s,position});
        return SwingChoices(s,At(position),CustomGraphHelper.GuessDirection(forward),distance,
            (bool)upgraded.GetValue(ability),map,(GameObject)passMarker.GetValue(ability),(GameObject)finalMarker.GetValue(ability));
    }
    // The main exit selects the bow at the end of the run, before reversal.
    // Side exits keep their own landing pivots and headings. A square ship uses
    // the same grid-aligned rect as normal movement. Resolve by tile center so
    // a snapped TargetWrapper and the raw mouse position always agree.
    static void SwingBox(StarshipEntity s,Landing move,out int x,out int z){
        var anchor=move.approach.HasValue?move.runEnd:move.stop;
        x=anchor.XCoordinateInGrid;z=anchor.ZCoordinateInGrid;
        var r=s.SizeRect;
        if(r.Height==r.Width){x+=r.xmin;z+=r.ymin;return;}
        int heading=move.approach??move.facing;
        int dx=X[heading],dz=Z[heading],last=r.Width-1;
        x+=dx<0?-last:dx>0?0:(r.Width==3?-1:Math.Min(0,dz));
        z+=dz<0?-last:dz>0?0:(r.Width==3?-1:Math.Min(0,-dx));
    }
    static Landing PickSwing(StarshipEntity s,Dictionary<Node,Landing> choices,Node tile,out Vector3 center){
        center=Vector3.zero;
        if(tile==null)return null;
        int w=s.SizeRect.Width;
        float half=(w-1)*.5f,best=float.MaxValue;
        Landing picked=null;
        foreach(var move in choices.Values){
            SwingBox(s,move,out int x,out int z);
            int i=tile.XCoordinateInGrid-x,j=tile.ZCoordinateInGrid-z;
            if(i<0 || j<0 || i>=w || j>=w)continue;
            float cost=move.stop==tile?-1f:(i-half)*(i-half)+(j-half)*(j-half);
            if(cost>=best)continue;
            best=cost;picked=move;
        }
        if(picked!=null)BowCenter(s,picked,out center);
        return picked;
    }
    static bool BowCenter(StarshipEntity s,Landing move,out Vector3 center){
        center=Vector3.zero;
        var n=move.stop;
        if(!(n.Graph is CustomGridGraph graph))return false;
        SwingBox(s,move,out int x,out int z);
        float half=(s.SizeRect.Width-1)*.5f;
        center=n.Vector3Position+Axis(graph,n,1,0)*(x-n.XCoordinateInGrid+half)
            +Axis(graph,n,0,1)*(z-n.ZCoordinateInGrid+half);
        return true;
    }
    static bool SwingHover(Vector3 pos,out Vector3 center,out int width){
        center=Vector3.zero;width=0;
        var g=Game.Instance;
        if(!enabled || (!swingReady && !strafeReady) || g.IsUnloading || !g.IsSpaceCombat ||
           !(g.CursorController?.SelectedAbility is AbilityData data) ||
           !(data.Caster is StarshipEntity s) || s.IsDisposed || g.TurnController.CurrentUnit!=s ||
           (!WideMove(s) && !SquareSwing(s)) || g.VirtualPositionController==null ||
           UnitPredictionManager.Instance==null || data.Blueprint==null)return false;
        foreach(var component in data.Blueprint.ComponentsArray){
            if(strafeReady && component is Strafe strafe && WideMove(s)){
                width=s.SizeRect.Width;
                var tile=At(pos);
                if(tile==null)return false;
                var start=At(g.VirtualPositionController.GetDesiredPosition(s));
                int d=CustomGraphHelper.GuessDirection(UnitPredictionManager.Instance.CurrentUnitDirection);
                var choices=SideChoices(s,start,d,strafe);
                return choices.TryGetValue(tile,out var move) && BowCenter(s,move,out center);
            }
            if(!swingReady || !(component is Swing ability))continue;
            width=s.SizeRect.Width;
            var plan=SwingPlan(ability,s,g.VirtualPositionController.GetDesiredPosition(s),UnitPredictionManager.Instance.CurrentUnitDirection);
            return PickSwing(s,plan,At(pos),out center)!=null;
        }
        return false;
    }
    public static void SquareSwingDelivery(Swing __instance,AbilityExecutionContext __0,ref TargetWrapper __1){
        if(!swingReady || __1==null || !(__0.Caster is StarshipEntity s) || !SquareSwing(s) ||
           !(bool)upgraded.GetValue(__instance))return;
        try{
            var move=PickSwing(s,SwingPlan(__instance,s,s.Position,s.Forward),At(__1.Point),out _);
            if(move!=null)__1=new TargetWrapper(move.stop.Vector3Position);
        }catch(Exception e){Fail(e);}
    }
    public static bool SwingAvailable(Swing __instance,MechanicEntity __0,ref bool __result){
        if(!swingReady || !enabled || !(__0 is StarshipEntity s))return true;
        __result=false;
        var game=Game.Instance;
        if(game==null || game.IsUnloading || game.VirtualPositionController==null || UnitPredictionManager.Instance==null)return false;
        if(!WideMove(s))return true;
        try{
            __result=SwingPlan(__instance,s,game.VirtualPositionController.GetDesiredPosition(s),UnitPredictionManager.Instance.CurrentUnitDirection).Count!=0;
        }catch(Exception e){Fail(e);}
        return false;
    }
    public static bool SwingTarget(Swing __instance,AbilityData __0,TargetWrapper __1,Vector3 __2,ref bool __result){
        if(!swingReady || !(__0.Caster is StarshipEntity s) || (!WideMove(s) && !SquareSwing(s)))return true;
        __result=false;
        try{
            if(UnitPredictionManager.Instance!=null && __1!=null && At(__1.Point) is Node n)
                __result=PickSwing(s,SwingPlan(__instance,s,__2,UnitPredictionManager.Instance.CurrentUnitDirection),n,out _)!=null;
        }catch(Exception e){Fail(e);}
        return false;
    }
    public static bool SwingDisplay(Swing __instance,StarshipEntity __0,Vector3 __1,Vector3 __2,ref Tiles __result){
        if(!swingReady || !WideMove(__0))return true;
        __result=new Tiles();
        try{SwingPlan(__instance,__0,__1,__2,__result);}catch(Exception e){Fail(e);__result.Clear();}
        return false;
    }
    public static bool PrepareSwing(object iterator,Swing ability,StarshipEntity s,TargetWrapper target,ref Node[] route){
        if(!swingReady || !WideMove(s))return false;
        route=null;
        try{
            var choices=SwingPlan(ability,s,s.Position,s.Forward);
            Landing picked=null;
            if((bool)upgraded.GetValue(ability)){
                if(target==null || (picked=PickSwing(s,choices,At(target.Point),out _))==null)return true;
            }else foreach(var x in choices.Values){picked=x;break;}
            if(picked!=null){
                swings.Add(iterator,picked);
                route=new[]{picked.runEnd};
            }
        }catch(Exception e){Fail(e);}
        return true;
    }
    public static bool FinishSwing(object iterator,StarshipEntity s){
        if(!swings.TryGetValue(iterator,out var choice))return false;
        swings.Remove(iterator);
        if(At(s.Position)!=choice.runEnd || !s.Navigation.CanStand(choice.stop,choice.facing)){
            Log("Swing Run interrupted or landing occupied. Keeping current position.");
            return true;
        }
        s.SetOrientation(CustomGraphHelper.GetOrientationFromDirection(choice.facing));
        s.Position=choice.stop.Vector3Position;
        Log("Swing Run destination="+choice.stop.CoordinatesInGrid+" heading="+choice.facing);
        return true;
    }

    // Hooks below target the Code.dll builds checked in CheckGameBuild. Each
    // iterator resumes native animation, cost, effects and blocker handling.
    static CodeInstruction CallMove(string name)=>new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod(name));
    static IEnumerable<CodeInstruction> MoveField(Type it,string field){
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return new CodeInstruction(OpCodes.Ldfld,LineField(it,field));
    }
    const string ActorField="<starship>5__2";
    public static IEnumerable<CodeInstruction> SwingIL(IEnumerable<CodeInstruction> instructions,ILGenerator generator,MethodBase original){
        var code=new List<CodeInstruction>(instructions);
        var it=original.DeclaringType;
        int start=code.FindIndex(i=>i.opcode==OpCodes.Stfld && Equals(i.operand,LineField(it,"<startNode>5__3")));
        int targets=code.FindIndex(i=>i.operand is MethodInfo m && m.Name=="GetTargetNodes");
        int rotate=code.FindIndex(i=>i.opcode==OpCodes.Ldfld && Equals(i.operand,upgraded));
        int skip=code.FindIndex(i=>i.opcode==OpCodes.Beq_S || i.opcode==OpCodes.Beq);
        if(start<0 || targets<=start || code[targets+1].opcode!=OpCodes.Stloc_2 ||
           rotate<=targets || code[rotate-1].opcode!=OpCodes.Ldloc_1 || skip<=rotate ||
           !(code[skip].operand is Label done))throw new InvalidOperationException("Swing Run flow changed");
        var ready=generator.DefineLabel();
        code[targets+2].labels.Add(ready);
        for(int i=0;i<code.Count;i++){
            if(i==rotate-1){
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                foreach(var op in MoveField(it,ActorField))yield return op;
                yield return CallMove("FinishSwing");
                yield return new CodeInstruction(OpCodes.Brtrue,done);
            }
            yield return code[i];
            if(i==start){
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldloc_1);
                foreach(var op in MoveField(it,ActorField))yield return op;
                foreach(var op in MoveField(it,"target"))yield return op;
                yield return new CodeInstruction(OpCodes.Ldloca_S,(byte)2);
                yield return CallMove("PrepareSwing");
                yield return new CodeInstruction(OpCodes.Brtrue,ready);
            }
        }
    }
    public static StarshipEntity StrafeContact(StarshipEntity native,StarshipEntity edge)=>edge??native;
    public static int SmoothStrafeSteps(StarshipEntity ship,StarshipEntity contact,Vector3 start,Vector3 end){
        if(contact!=null || !master || !settings.GradualAcceleration || !InBattle() ||
           ship!=Game.Instance.Player.PlayerShip)return 0;
        var lobby=Kingmaker.Networking.PhotonManager.Lobby;
        if(lobby!=null && lobby.IsPlaying)return 0;
        // A diagonal neighbour is still one grid step.
        var delta=end-start;
        int steps=Mathf.RoundToInt(Mathf.Max(Mathf.Abs(delta.x),Mathf.Abs(delta.z))/GraphParamsMechanicsCache.GridCellSize);
        return steps>=1 && steps<=3?steps:0;
    }
    // Time units are cells at cruise speed (three per native Strafe duration).
    // A smoothstep speed ramp averages its two endpoint speeds, so each
    // half-cell takes 1 / (initial speed + final speed) time units.
    const float strafeLowSpeed=0.3f;
    const float slowTime=1f/strafeLowSpeed,fastTime=1f/(strafeLowSpeed+1f);
    static float StrafeTimeUnits(int steps)=>steps==1?2f*slowTime:2f*(slowTime+fastTime)+(steps-2);
    public static float StrafeDuration(float duration,int steps)=>steps==0?duration:duration*(StrafeTimeUnits(steps)/3f);
    // Integral of smoothstep, giving continuous speed and acceleration at joins.
    static float StrafeIntegral(float u)=>u*u*u*(1f-0.5f*u);
    public static float StrafeProgress(float t,int steps){
        if(steps==0)return t;
        // Mirror the first half for braking. One-cell slides only use the slow ramp.
        float elapsed=(t<=0.5f?t:1f-t)*StrafeTimeUnits(steps);
        float cells;
        if(elapsed<=slowTime)cells=StrafeIntegral(elapsed/slowTime);
        else if(elapsed<slowTime+fastTime){
            float u=(elapsed-slowTime)/fastTime;
            cells=0.5f+fastTime*(strafeLowSpeed*u+(1f-strafeLowSpeed)*StrafeIntegral(u));
        }else cells=1f+(elapsed-(slowTime+fastTime));
        return t<=0.5f?cells/steps:1f-cells/steps;
    }
    public static IEnumerable<CodeInstruction> StrafeIL(IEnumerable<CodeInstruction> instructions,ILGenerator generator,MethodBase original){
        var hit=generator.DeclareLocal(typeof(StarshipEntity));
        var steps=generator.DeclareLocal(typeof(int));
        int picks=0,contacts=0,rebounds=0,slides=0,times=0,writes=0;
        bool duration=false,progress=false;
        foreach(var i in instructions){
            // Only the outbound Lerp consumes elapsed / strafeTime. The iterator
            // retains the resolved native or hull-edge contact across frames.
            if(progress && i.Calls(AccessTools.Method(typeof(Vector3),nameof(Vector3.Lerp)))){
                slides++;
                yield return new CodeInstruction(OpCodes.Ldloc,steps);
                yield return CallMove(nameof(StrafeProgress));
            }
            progress=duration && i.opcode==OpCodes.Div;
            duration=i.opcode==OpCodes.Ldfld && i.operand is FieldInfo f && f.DeclaringType==typeof(Strafe) && f.Name=="strafeTime";
            if(rangeModule && contacts==0 && i.operand is MethodInfo lerp && lerp.DeclaringType==typeof(Vector3) && lerp.Name=="Lerp"){
                rebounds++;
                yield return new CodeInstruction(OpCodes.Ldloc_1);
                foreach(var op in MoveField(original.DeclaringType,ActorField))yield return op;
                yield return CallMove(nameof(StrafeRebound));
                continue;
            }
            yield return i;
            if(i.operand is MethodInfo setter && setter.Name=="set_Position"){
                foreach(var op in MoveField(original.DeclaringType,ActorField))yield return op;
                yield return new CodeInstruction(OpCodes.Ldc_I4,++writes);
                yield return CallMove(nameof(StrafePositionWritten));
            }
            if(duration){
                // The loop checks the deadline before dividing elapsed time by it.
                // Compute steps at that check on every MoveNext, including resumes.
                if(++times==1){
                    yield return new CodeInstruction(OpCodes.Dup);
                    foreach(var field in new[]{ActorField,"<bulkingTarget>5__6","<startPosition>5__3","<endPosition>5__4"})
                        foreach(var op in MoveField(original.DeclaringType,field))yield return op;
                    yield return CallMove(nameof(TraceStrafeSteps));
                    yield return new CodeInstruction(OpCodes.Stloc,steps);
                }
                yield return new CodeInstruction(OpCodes.Ldloc,steps);
                yield return CallMove(nameof(StrafeDuration));
            }
            if(i.opcode==OpCodes.Stloc_2){
                picks++;
                var ok=generator.DefineLabel();
                yield return new CodeInstruction(OpCodes.Ldloc_1);
                foreach(var op in MoveField(original.DeclaringType,ActorField))yield return op;
                yield return new CodeInstruction(OpCodes.Ldloca_S,(byte)2);
                yield return new CodeInstruction(OpCodes.Ldloca,hit);
                yield return CallMove("StrafePick");
                yield return new CodeInstruction(OpCodes.Brtrue,ok);
                yield return new CodeInstruction(OpCodes.Ldc_I4_0);
                yield return new CodeInstruction(OpCodes.Ret);
                var nop=new CodeInstruction(OpCodes.Nop);nop.labels.Add(ok);yield return nop;
            }
            if(i.operand is MethodInfo m && m.Name=="GetEnemyAtNode"){
                contacts++;
                yield return new CodeInstruction(OpCodes.Ldloc,hit);
                yield return CallMove("StrafeContact");
            }
        }
        if(picks!=1 || contacts!=1 || times!=2 || slides!=1 || writes!=3 || (rangeModule && rebounds!=1))throw new InvalidOperationException("Strafe flow changed");
    }
    public static IEnumerable<CodeInstruction> JumpStrideIL(IEnumerable<CodeInstruction> instructions){
        int count=0,ranges=0;
        foreach(var i in instructions){
            yield return i;
            if(rangeModule && i.operand is MethodInfo adjust && adjust.Name.Contains("g__AdjustDistance")){
                ranges++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Ldarg_3);
                yield return CallMove(nameof(JumpRange));
            }
            if(i.operand is MethodInfo m && m.Name=="get_Width" && m.DeclaringType==typeof(IntRect)){
                count++;
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return CallMove("JumpStep");
                if(rangeModule){
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return CallMove(nameof(RangeStride));
                }
            }
        }
        if(count!=1 || (rangeModule && ranges!=2))throw new InvalidOperationException("Jump stride changed");
    }
    public static IEnumerable<CodeInstruction> JumpIL(IEnumerable<CodeInstruction> instructions,MethodBase original){
        var it=original.DeclaringType;
        var exit=LineField(it,"<exitPosition>5__4");int count=0;
        foreach(var i in instructions){
            yield return i;
            if(i.opcode==OpCodes.Stfld && Equals(i.operand,exit)){
                count++;
                foreach(var field in new[]{ActorField,exit.Name,"<jumpedOverUnits>5__3"})
                    foreach(var op in MoveField(it,field))yield return op;
                yield return CallMove("JumpSweep");
            }
        }
        if(count!=1)throw new InvalidOperationException("Jump destination changed");
    }
}
}



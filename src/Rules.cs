using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Networking;
using Kingmaker.Pathfinding;
using Kingmaker.UnitLogic.Abilities.Components;
using Pathfinding;
using UnityEngine;
using Warhammer.SpaceCombat.Blueprints;
using Warhammer.SpaceCombat.Blueprints.Slots;
using Warhammer.SpaceCombat.StarshipLogic.Abilities;
using Slot=Warhammer.SpaceCombat.StarshipLogic.Weapon.WeaponSlot;
using Nav=Kingmaker.SpaceCombat.StarshipLogic.Parts.PartStarshipNavigation;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;

namespace LargeShipGridFix {
public static partial class Grid {
    static readonly ConditionalWeakTable<ShipPath,object> routes=new ConditionalWeakTable<ShipPath,object>();
    static readonly object mark=new object();
    static FieldInfo stride;
    static bool rules;
    static bool Fine(ShipPath p){return enabled && p!=null && routes.TryGetValue(p,out _);}
    static bool Eligible(StarshipEntity s)=>rules && enabled && LargeFlagship(s);
    static bool LargeFlagship(StarshipEntity s){
        return s!=null && Game.Instance?.Player?.PlayerShip==s &&
            (PhotonManager.Lobby==null || !PhotonManager.Lobby.IsPlaying) && s.SizeRect.Width>=2 && s.SizeRect.Width<=3;
    }
    static void CheckGameBuild(){
        // Routine updates change the module ID even when all patch targets are unchanged.
        string id=typeof(Game).Module.ModuleVersionId.ToString();
        if(id!="403eec2d-f455-4166-b0ce-fe546f0594a2" && // 1.7.2.2442
           id!="fbec8826-6309-47cd-b032-e97bcf69ae4a")   // 1.7.2.2533
            Log("Warning: untested Code.dll build "+id+". Attempting normal patch installation.");
    }
    static void InstallRules(Harmony h){
        stride=AccessTools.Field(typeof(ShipPath),"PathNodeSize")??throw new MissingFieldException("PathNodeSize");
        if(stride.FieldType!=typeof(int))throw new InvalidOperationException("Unexpected ship stride type");
        h.Patch(AccessTools.Method(typeof(ShipPath),"Setup"),prefix:Hook("Reused"));
        h.Patch(AccessTools.PropertyGetter(typeof(ShipPath),"PathBlockMode"),postfix:Hook("Transit"));
        h.Patch(AccessTools.Method(typeof(WarhammerTraversalProvider),"CanTraverseEndNode"),transpiler:Hook("EndOccupancyIL"));
        h.Patch(AccessTools.Method(typeof(ShipPath),"OpenSuccessor"),transpiler:Hook("ShipStopIL"));
        h.Patch(AccessTools.Method(typeof(Nav),"FindPath"),transpiler:Hook("Reconstruct"));
        h.Patch(AccessTools.Method(typeof(Nav),"FindReachableTiles"),transpiler:Hook("Prepare"));
        h.Patch(AccessTools.Method(typeof(Slot),"GetRestrictedFiringArcNodes"),prefix:Hook("PreviewStart"),postfix:Hook("PreviewDone"),finalizer:Hook("EndArc"));
        h.Patch(AccessTools.Method(typeof(Slot),"IsTargetInsideRestrictedFiringArc"),prefix:Hook("ValidationStart"),postfix:Hook("CheckPoint"),finalizer:Hook("EndArc"));
        h.Patch(AccessTools.Method(typeof(Slot),"GetFiringArcSourceNodesOffsets"),postfix:Hook("Prow"));
        h.Patch(AccessTools.Method(typeof(RestrictedFiringAreaComponent),"GetRestrictedArea"),postfix:Hook("Placement"));
        var click=AccessTools.Method(typeof(Kingmaker.Controllers.Units.UnitCommandsRunner),"MoveSelectedUnitToPointTB",new[]{typeof(Vector3)});
        RequireLocal(click,0,typeof(Node));
        h.Patch(click,transpiler:Hook("MapClick"),finalizer:Hook("FinishClick"));
        var spawn=typeof(Kingmaker.UnitLogic.Mechanics.Actions.WarhammerContextActionSpawnChildStarship);
        getContext=AccessTools.PropertyGetter(typeof(Kingmaker.UnitLogic.Mechanics.Actions.ContextAction),"Context")??throw new MissingMemberException("Context");
        h.Patch(AccessTools.Method(spawn,"RunAction"),prefix:Hook("StartLaunch"),finalizer:Hook("EndLaunch"));
        h.Patch(AccessTools.Method(spawn,"SpawnStarship"),prefix:Hook("FaceOut"));
        InstallAnchors(h); InstallRam(h); InstallLine(h); InstallManeuvers(h);
        rules=true;
    }
    // These transpilers address specific local slots in the original game methods.
    static void RequireLocal(MethodInfo method,int index,Type type){
        var locals=method?.GetMethodBody()?.LocalVariables;
        if(locals==null || index>=locals.Count || locals[index].LocalType!=type)
            throw new InvalidOperationException("Unexpected local "+index+" in "+method);
    }
    public static IEnumerable<CodeInstruction> MapClick(IEnumerable<CodeInstruction> instructions){
        bool found=false;
        foreach(var i in instructions){
            yield return i;
            // Resolve just after the game selects its raw cell, before walkability and route checks.
            if(!found && i.opcode==OpCodes.Stloc_0){
                found=true;
                yield return new CodeInstruction(OpCodes.Ldloc_0);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("Click"));
                yield return new CodeInstruction(OpCodes.Stloc_0);
            }
        }
        if(!found)throw new InvalidOperationException("Movement click hook missing");
    }
    public static void Reused(ShipPath __instance){routes.Remove(__instance);}
    // Only alter regular movement paths as the owning navigation constructs them, before dispatch.
    public static ShipPath Configure(ShipPath p,Nav nav){
        try{
            if(p!=null && Eligible(nav.Owner)){
                routes.Add(p,mark);
                try{stride.SetValue(p,1);}catch{routes.Remove(p);throw;}
            }
        }catch(Exception e){Fail(e);}
        return p;
    }
    public static IEnumerable<CodeInstruction> Prepare(IEnumerable<CodeInstruction> instructions){
        int found=0;
        foreach(var i in instructions){
            yield return i;
            if(i.operand is MethodInfo m && m.DeclaringType==typeof(ShipPath) && m.Name=="Construct"){
                found++;yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("Configure"));
            }
        }
        if(found!=1)throw new InvalidOperationException("Unexpected path factory");
    }
    // The path search checks unit transit separately from the native final footprint test.
    public static void Transit(ShipPath __instance,ref BlockMode __result){
        if(Fine(__instance))__result=BlockMode.Ignore;
    }
    // Pathfinding can run on a worker. Never change the ship or provider's
    // stored size. Scope the smaller occupancy test to this specific call.
    [ThreadStatic] static IWarhammerTraversalProvider compactProvider;
    static bool CompactStop(ShipPath path)=>path!=null && Fine(path) && settings!=null && !settings.FullHullClearance;
    public static IntRect StopSize(IntRect size,WarhammerTraversalProvider owner){
        return compactProvider!=null && ReferenceEquals(compactProvider,owner) && LongHull(size)
            ?new IntRect(0,0,0,1):size;
    }
    public static bool ShipStop(IWarhammerTraversalProvider owner,GraphNode node,int direction,ShipPath path){
        var old=compactProvider;
        try{
            compactProvider=CompactStop(path)?owner:null;
            return owner.CanTraverseEndNode(node,direction);
        }finally{compactProvider=old;}
    }
    static bool TurnStop(Nav nav,WarhammerTraversalProvider owner,Node node,int direction,ShipPath path=null){
        var old=compactProvider;
        try{
            compactProvider=CompactStop(path??shown)?owner:null;
            return nav.CanStand(node,direction);
        }finally{compactProvider=old;}
    }
    public static IEnumerable<CodeInstruction> ShipStopIL(IEnumerable<CodeInstruction> instructions){
        int count=0;
        foreach(var i in instructions){
            if(i.operand is MethodInfo m && m.DeclaringType==typeof(IWarhammerTraversalProvider) && m.Name=="CanTraverseEndNode"){
                count++;
                i.opcode=OpCodes.Ldarg_0;i.operand=null;
                yield return i;
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("ShipStop"));
            }else yield return i;
        }
        if(count!=1)throw new InvalidOperationException("Unexpected ship endpoint check");
    }
    public static IEnumerable<CodeInstruction> EndOccupancyIL(IEnumerable<CodeInstruction> instructions){
        int count=0;
        foreach(var i in instructions){
            yield return i;
            // Only the GetNodes loop after IsAllowedByRestrictedArea reads this field.
            if(i.opcode==OpCodes.Ldfld && i.operand is FieldInfo f && f.Name=="m_SizeRect" && f.FieldType==typeof(IntRect)){
                count++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("StopSize"));
            }
        }
        if(count!=1)throw new InvalidOperationException("Unexpected occupancy footprint check");
    }
    public static Node Destination(Nav nav,Node start,IntRect size,Node raw){
        return Fine(nav.ReachableTiles)?raw:resolve(nav,start,size,raw);
    }
    public static int Step(int width,Nav nav){return Fine(nav.ReachableTiles)?1:width;}
    public static IEnumerable<CodeInstruction> Reconstruct(IEnumerable<CodeInstruction> instructions){
        int found=0,steps=0;
        foreach(var i in instructions){
            var m=i.operand as MethodInfo;
            if(m!=null && m.DeclaringType==typeof(Nav) && m.Name=="GetNodeInMetagrid"){
                found++;i.opcode=OpCodes.Call;i.operand=typeof(Grid).GetMethod("Destination");
            }
            yield return i;
            if(m!=null && m.DeclaringType==typeof(IntRect) && m.Name=="get_Width"){
                steps++;yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("Step"));
            }
        }
        if(found!=1 || steps!=1)throw new InvalidOperationException("Unexpected route reconstruction");
    }
    // Scope the correction to the same launcher in the preview and point-validation code.
    public sealed class Arc {
        public RestrictedFiringAreaComponent area;
        public Vector2Int[] offsets;
        public bool wide;
        public Dictionary<Node,int> courses;
        public int direction,originWidth;
        public HashSet<Node> cells;
    }
    [ThreadStatic] static Arc arc;
    static int logged=-1,previousCount=-1;
    public static void PreviewDone(Slot __instance,HashSet<Node> __result){ TraceArea(__instance,__result);
        if(arc==null || arc.originWidth!=0 || __result==null)return;
        if(arc.wide)__result.IntersectWith(arc.cells);
        if(previousCount==__result.Count)return;
        previousCount=__result.Count;Log("Torpedo preview direction="+arc.direction+" available="+previousCount);
    }
    public static void CheckPoint(Slot __instance,Kingmaker.Utility.TargetWrapper __0,ref bool __result){ TraceArcResult(__instance,__0,__result);
        if(!__result || arc==null || !arc.wide || __0==null)return;
        var point=GridAreaHelper.GetNearestNodeXZUnwalkable(__0.Point);
        __result=point!=null && arc.cells.Contains(point);
    }
    public static void PreviewStart(Slot __instance,RestrictedFiringAreaComponent __1,Node __2,int? __3,out Arc __state){
        __state=arc;arc=BeginArc(__instance,__1,__2,__3);
    }
    public static void ValidationStart(Slot __instance,RestrictedFiringAreaComponent __2,Node __3,int? __4,out Arc __state){
        __state=arc;arc=BeginArc(__instance,__2,__3,__4);
    }
    public static void EndArc(Arc __state){arc=__state;}
    static Arc MakeArc(Slot slot,RestrictedFiringAreaComponent area,Node start,int? facing){
        try{
            if(slot.Type!=WeaponSlotType.Prow || !(slot.Owner is StarshipEntity s) || !Eligible(s) ||
                slot.Weapon?.Blueprint.WeaponType!=StarshipWeaponType.TorpedoTubes)return null;
            int dir=facing??CustomGraphHelper.GuessDirection(s.Forward);
            bool wide=LongHull(s.SizeRect);
            if(dir<0 || dir>7 || (!wide && (area==null || dir<4)))return null;
            start=start??GridAreaHelper.GetNearestNodeXZUnwalkable(s.Position);
            if(start==null || !(start.Graph is CustomGridGraph graph))return null;
            int dx=X[dir],dz=Z[dir];
            var hull=new HashSet<Node>();
            var front=new List<Node>();
            int best=int.MinValue;
            foreach(var n in GridAreaHelper.GetNodes(start,s.SizeRect,dir)){
                if(n==null || !hull.Add(n))continue;
                int projection=n.XCoordinateInGrid*dx+n.ZCoordinateInGrid*dz;
                if(projection>best){best=projection;front.Clear();}
                if(projection==best)front.Add(n);
            }
            if(front.Count==0)return null;
            if(!wide && front.Count>1)front.RemoveRange(1,front.Count-1);
            var result=new Arc{area=area,direction=dir,wide=wide,cells=new HashSet<Node>(),courses=new Dictionary<Node,int>(),offsets=new Vector2Int[front.Count]};
            for(int i=0;i<front.Count;i++){
                var bow=front[i];
                result.offsets[i]=bow.CoordinatesInGrid-start.CoordinatesInGrid;
                // Both front cells contribute a three-cell fan on a cardinal
                // heading. On a diagonal only the leading corner contributes.
                if(wide){
                    for(int delta=-1;delta<=1;delta++){
                        int d=dir;
                        if(delta!=0)d=Dir(Math.Sign(dx+delta*dz),Math.Sign(dz-delta*dx));
                        var cell=graph.GetNode(bow.XCoordinateInGrid+X[d],bow.ZCoordinateInGrid+Z[d]);
                        if(cell!=null && !hull.Contains(cell))result.cells.Add(cell);
                    }
                }else{
                    for(int x=1;x<=2;x++)for(int z=1;z<=2;z++){
                        var cell=graph.GetNode(bow.XCoordinateInGrid+x*dx,bow.ZCoordinateInGrid+z*dz);
                        if(cell!=null && !hull.Contains(cell))result.cells.Add(cell);
                    }
                }
            }
            if(wide && dir>=4 && front.Count==1)AddShoulders(result,start,front[0],graph,hull,s.SizeRect.Width);
            if(ExtraLarge(s.SizeRect) && dir<4 && front.Count==3){
                int cx=0,cz=0;
                foreach(var n in front){cx+=n.XCoordinateInGrid;cz+=n.ZCoordinateInGrid;}
                foreach(var n in result.cells){
                    int side=(n.XCoordinateInGrid-cx/3)*dz-(n.ZCoordinateInGrid-cz/3)*dx;
                    if(Math.Abs(side)==2)result.courses[n]=Dir(dx+Math.Sign(side)*dz,dz-Math.Sign(side)*dx);
                }
            }
            if(logged!=dir){logged=dir;previousCount=-1;Log("Torpedo bow direction="+dir+" sources="+result.offsets.Length+" candidates="+result.cells.Count+" restricted="+(area!=null));}
            return result;
        }catch(Exception ex){Fail(ex);return null;}
    }
    // Each shoulder supplies one extra adjacent cell. For a northwest bow
    // these are the north cell above the right shoulder and the west cell
    // beside the lower shoulder. The inner three retain the game's rotation.
    static void AddShoulders(Arc result,Node start,Node bow,CustomGridGraph graph,HashSet<Node> hull,int width){
        var sources=new List<Vector2Int>(result.offsets);
        int d=result.direction;
        foreach(int course in new[]{Dir(X[d],0),Dir(0,Z[d])})
        for(int depth=1;depth<width;depth++){
            int x=bow.XCoordinateInGrid-depth*(X[d]-X[course]);
            int z=bow.ZCoordinateInGrid-depth*(Z[d]-Z[course]);
            var shoulder=graph.GetNode(x,z);
            var outer=graph.GetNode(x+X[course],z+Z[course]);
            if(shoulder==null || !hull.Contains(shoulder) || outer==null || hull.Contains(outer))continue;
            sources.Add(shoulder.CoordinatesInGrid-start.CoordinatesInGrid);
            result.cells.Add(outer);
            if(depth==width-1)result.courses[outer]=course;
        }
        result.offsets=sources.ToArray();
    }
    static MethodInfo getContext;
    [ThreadStatic] static Slot launchSlot;
    public static void StartLaunch(Kingmaker.UnitLogic.Mechanics.Actions.WarhammerContextActionSpawnChildStarship __instance,out Slot __state){
        __state=launchSlot;launchSlot=null;
        if(!enabled)return;
        try{
            var ctx=(Kingmaker.UnitLogic.Mechanics.MechanicsContext)getContext.Invoke(__instance,null);
            launchSlot=(ctx as Kingmaker.UnitLogic.Abilities.AbilityExecutionContext??ctx?.SourceAbilityContext)?.Ability?.StarshipWeaponSlot;
        }catch(Exception e){Fail(e);}
    }
    public static void EndLaunch(Slot __state){launchSlot=__state;}
    public static void FaceOut(Vector3 __1,ref Quaternion? __2,object __3){
        var slot=launchSlot;
        launchSlot=null;
        try{
            if(slot==null || __2.HasValue || !(__3 is StarshipEntity s) || slot.Owner!=s ||
               !Eligible(s) || !LongHull(s.SizeRect) || !Game.Instance.IsSpaceCombat)return;
            int d=CustomGraphHelper.GuessDirection(s.Forward);
            if(d<0 || d>7 || (d<4 && !ExtraLarge(s.SizeRect)))return;
            var pattern=MakeArc(slot,null,null,d);
            var point=GridAreaHelper.GetNearestNodeXZUnwalkable(__1);
            if(pattern==null || point==null || !pattern.courses.TryGetValue(point,out int course))return;
            __2=Quaternion.LookRotation(CustomGraphHelper.GetVector3Direction(course));
            Log("Outer torpedo heading="+d+" cell="+point.CoordinatesInGrid+" course="+course);
        }catch(Exception e){Fail(e);}
    }
    // Native firing sources use the corners of a width-by-width square.
    // Occupancy rotates around the pivot instead. Translate the entire
    // pattern, retaining longitudinal slot offsets and battery widths.
    static Arc BeginArc(Slot slot,RestrictedFiringAreaComponent area,Node start,int? facing){
        try{
            if(!enabled || slot==null || !(slot.Owner is StarshipEntity s) || !Eligible(s))return null;
            if(slot.Weapon?.Blueprint.WeaponType==StarshipWeaponType.TorpedoTubes)
                return MakeArc(slot,area,start,facing);
            if(!LongHull(s.SizeRect) || !Game.Instance.IsSpaceCombat)return null;
            if(slot.Type!=WeaponSlotType.Prow && slot.Type!=WeaponSlotType.Dorsal &&
               slot.Type!=WeaponSlotType.Port && slot.Type!=WeaponSlotType.Starboard)return null;
            int dir=facing??CustomGraphHelper.GuessDirection(s.Forward);
            if(dir<0 || dir>7)return null;
            return new Arc{direction=dir,originWidth=s.SizeRect.Width};
        }catch(Exception e){Fail(e);return null;}
    }
    static bool loggedOrigins;
    public static void Prow(int __0,RestrictedFiringArc __2,ref Vector2Int[] __result){
        if(arc==null || __0!=arc.direction)return;
        if(arc.originWidth==0){
            if(__2==RestrictedFiringArc.Fore)__result=arc.offsets;
            return;
        }
        if(__2!=RestrictedFiringArc.Fore && __2!=RestrictedFiringArc.Port && __2!=RestrictedFiringArc.Starboard)return;
        __result=AlignOrigins(__result,arc.originWidth,__0);
    }
    public static Vector2Int[] AlignOrigins(Vector2Int[] source,int width,int d){
        if(source==null || source.Length==0 || (width!=2 && width!=3) || d<0 || d>7)return source;
        int span=width-1;
        // The extra column of an even hull is on its right. For a diagonal
        // bow, match the leading corner on both axes.
        int low=span/2,high=span-low;
        int x=X[d]<0?-span:X[d]>0?0:Z[d]>0?-low:-high;
        int z=Z[d]<0?-span:Z[d]>0?0:X[d]>0?-high:-low;
        bool diagonalRear=width==3 && d>=4 && source.Length==5;
        if(x==0 && z==0 && !diagonalRear)return source;
        // The game caches source arrays and can share them with other ships.
        var aligned=new Vector2Int[source.Length];
        for(int i=0;i<source.Length;i++){
            int u=source[i].x+x,v=source[i].y+z;
            // At the last diagonal row the two extreme lanes end earlier.
            // Keep each on its own lane, at the nearest occupied stern cell.
            if(diagonalRear && Math.Min(u*X[d],v*Z[d]) < -width){
                u+=X[d];v+=Z[d];
            }
            aligned[i]=new Vector2Int(u,v);
        }
        if(!loggedOrigins){
            loggedOrigins=true;
            Log("Firing origins aligned width="+width+" heading="+d+" shift=("+x+","+z+")");
        }
        return aligned;
    }
    public static void Placement(RestrictedFiringAreaComponent __instance,RestrictedFiringArc __1,HashSet<Node> __result){
        if(arc==null || arc.originWidth!=0 || !ReferenceEquals(arc.area,__instance) || __1!=RestrictedFiringArc.Fore || __result==null)return;
        __result.Clear();__result.UnionWith(arc.cells);
    }
}
}



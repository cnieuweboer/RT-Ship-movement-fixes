using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Kingmaker.Pathfinding;
using Pathfinding;
using UnityEngine;
using Nav=Kingmaker.SpaceCombat.StarshipLogic.Parts.PartStarshipNavigation;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;

namespace LargeShipGridFix {
public static partial class Grid {
    sealed class Turn {
        public Node source,end;
        public int heading,shift,at;
        public List<Node> original,waypoints;
        public string side;
    }
    static readonly Dictionary<Node,Turn> turns=new Dictionary<Node,Turn>();
    static Turn pending;
    static Nav spent;
    static FieldInfo provider;
    static readonly int[] X={0,1,0,-1,1,1,-1,-1},Z={-1,0,1,0,-1,1,1,-1};
    static int Dir(int x,int z){for(int i=0;i<8;i++)if(X[i]==x && Z[i]==z)return i;return -1;}
    static void InstallAnchors(Harmony h){
        h.Patch(AccessTools.Method(typeof(Kingmaker.UnitLogic.Commands.UnitMoveToProper),"OnStart"),prefix:Hook("BeginMove"));
        h.Patch(AccessTools.Method(typeof(Kingmaker.UI.PathRenderer.UnitPathManager),"AddPath"),postfix:Hook("CenterMarker"));
        provider=AccessTools.Field(typeof(Nav),"traversalProvider")??throw new MissingFieldException("traversalProvider");
        var confirm=AccessTools.Method(typeof(Kingmaker.UnitLogic.UnitHelper),"TryCreateMoveCommandTBShip");
        RequireLocal(confirm,2,typeof(ForcedPath));
        h.Patch(confirm,transpiler:Hook("BeforeConfirmation"));
        h.Patch(AccessTools.Method(typeof(Nav),"HandleUnitEndTurn"),postfix:Hook("TurnOver"));
        h.Patch(AccessTools.Method(typeof(Nav),"OnAreaBeginUnloading"),postfix:Hook("TurnOver"));
    }
    // Code.dll's TryCreateMoveCommandTBShip has already read cost and inertia
    // from the native path when it fetches the displayed path. Translate the
    // new path (local 2) before the game compares the two vector sequences.
    public static IEnumerable<CodeInstruction> BeforeConfirmation(IEnumerable<CodeInstruction> instructions){
        int found=0;
        foreach(var i in instructions){
            yield return i;
            if(i.operand is MethodInfo m && m.Name=="GetPath" &&
               m.DeclaringType==typeof(Kingmaker.UI.PathRenderer.UnitPathManager)){
                found++;
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldloc_2);
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call,typeof(Grid).GetMethod("ApplyTurn"));
            }
        }
        if(found!=1)throw new InvalidOperationException("Ship confirmation hook changed");
    }
    static Turn preview;
    static Nav previewOwner;
    static void ClearPreview(){preview=null;previewOwner=null;}
    public static void TurnOver(Nav __instance){
        if(spent==__instance)spent=null;
        if(previewOwner==__instance)ClearPreview();
    }
    // A canceled command never reaches OnStart. Compare the full chain because
    // the game can copy paths for execution and recycle the preview object.
    public static void BeginMove(Kingmaker.UnitLogic.Commands.UnitMoveToProper __instance){
        try{
            var plan=preview;
            if(plan==null || !(__instance.Executor is Kingmaker.EntitySystem.Entities.StarshipEntity s)
                || s.Navigation!=previewOwner)return;
            ClearPreview();
            var nodes=__instance.ForcedPath?.path;
            if(!Eligible(s) || nodes==null || nodes.Count!=plan.waypoints.Count)return;
            for(int i=0;i<nodes.Count;i++)if(nodes[i]!=plan.waypoints[i])return;
            spent=s.Navigation;
            Log("Turn started "+plan.side+" destination="+plan.end.CoordinatesInGrid);
        }catch(Exception e){Fail(e);}
    }
    // AddPath uses a fixed square offset. Read the actual arrival heading from
    // the submitted path even when the movement overlay has already cleared.
    public static void CenterMarker(object __0,Pathfinding.Path __1,GameObject ___m_CreatedPathEndDecal){
        try{
            if(!(__0 is Kingmaker.EntitySystem.Entities.StarshipEntity s) || !Eligible(s) ||
               !LongHull(s.SizeRect) || !Kingmaker.Game.Instance.IsSpaceCombat ||
               ___m_CreatedPathEndDecal==null || !___m_CreatedPathEndDecal.activeInHierarchy)return;
            var nodes=__1?.path;
            if(nodes==null || nodes.Count<2 || !(nodes[nodes.Count-1] is Node end)
                || !(nodes[nodes.Count-2] is Node prev))return;
            int d=Dir(end.XCoordinateInGrid-prev.XCoordinateInGrid,end.ZCoordinateInGrid-prev.ZCoordinateInGrid);
            if(d<0)return;
            var marker=___m_CreatedPathEndDecal.transform;
            var center=Bow(end,d,s.SizeRect,false);
            center.y=marker.position.y;
            marker.position=center;
        }catch(Exception e){Fail(e);}
    }

    public static void FinishClick(){pending=null;}

    // Twice the bow center relative to the game's integer pivot. For 2x4 hulls
    // the forward 2x2 square rotates about one corner. Reflect the opposite
    // turn about the current bow line and compensate only the shorter side.
    static readonly int[] BX={-1,1,1,-1,1,1,-1,-1},BZ={-1,-1,1,1,-1,1,1,-1};
    public static int AnchorStep(int from,int to)=>MirrorStep(from,to,false);
    static int MirrorStep(int from,int to,bool extended){
        if(from<0||from>7||to<0||to>7)return -1;
        int x=X[from],z=Z[from],norm=x*x+z*z;
        int side=X[to]*z-Z[to]*x,forward=X[to]*x+Z[to]*z;
        if(side==0 || (!extended && forward<0))return -1;
        int mirror=Dir(2*forward*x/norm-X[to],2*forward*z/norm-Z[to]);
        if(mirror<0)return -1;
        int mx=BX[mirror]-BX[from],mz=BZ[mirror]-BZ[from];
        int projection=2*(mx*x+mz*z)/norm;
        int dx=projection*x-mx+BX[from]-BX[to];
        int dz=projection*z-mz+BZ[from]-BZ[to];
        if((dx*z-dz*x)*side<=0 || dx%2!=0 || dz%2!=0)return -1;
        return Dir(dx/2,dz/2);
    }
    // The 3x6 pivot is centered across the hull. The outer lane is one
    // perpendicular grid step away, including on diagonal approaches.
    static int OuterLane(int from,int to){
        if(from<0 || from>7 || to<0 || to>7)return -1;
        int x=X[from],z=Z[from];
        int side=Math.Sign(X[to]*z-Z[to]*x);
        if(side==0 || X[to]*x+Z[to]*z<0)return -1;
        return Dir(side*z,-side*x);
    }
    static bool ExtendLane(Turn t,int facing){
        var route=t.original;
        var points=t.waypoints;
        if(t.heading==t.shift){
            // A quarter turn already travels along the offset. Extend the
            // last segment instead of inserting a kink at the first corner.
            points.AddRange(route);
            t.at=points.Count;
            var end=t.source.GetNeighbourAlongDirection(t.shift,false);
            if(end==null || points.Contains(end))return false;
            points.Add(end);
            return true;
        }
        // On a 45 degree turn merge the offset with the last forward
        // step. A diagonal approach needs two axial steps to cover it.
        int last=t.at-1;
        if(last==0)return false;
        for(int i=0;i<last;i++)points.Add(route[i]);
        t.at=last;
        if(facing>=4){
            var bridge=route[last-1].GetNeighbourAlongDirection(t.heading,false);
            if(bridge==null || points.Contains(bridge))return false;
            points.Add(bridge);
        }
        for(int i=last;i<route.Count;i++){
            var n=route[i].GetNeighbourAlongDirection(t.shift,false);
            if(n==null || points.Contains(n))return false;
            points.Add(n);
        }
        return true;
    }
    static Turn Plan(ShipPath path,Node start,Node source,int facing,int heading,int shift,Kingmaker.EntitySystem.Entities.StarshipEntity owner=null){
        owner=owner??ship;
        var rev=new List<Node>();var n=source;int d=heading;
        // Reconstruct from the same directional parent chain used by FindPath.
        while(n!=start){
            if(n==null || d<0 || d>7 || rev.Count>=path.Result.Count ||
               !path.Result.TryGetValue(n,out var cell) || cell.ParentDirections==null || d>=cell.ParentDirections.Length)return null;
            rev.Add(n);
            int parent=cell.ParentDirections[d];
            n=n.GetNeighbourAlongDirection(Dir(-X[d],-Z[d]),false);d=parent;
        }
        rev.Add(start);rev.Reverse();
        int at=1;
        while(at<rev.Count && rev[at-1].GetNeighbourAlongDirection(facing,false)==rev[at])at++;
        if(at==rev.Count)return null;
        var points=new List<Node>(rev.Count+1);
        var turn=new Turn{source=source,heading=heading,shift=shift,at=at,original=rev,waypoints=points,
            side=X[heading]*Z[facing]-Z[heading]*X[facing]>0?"starboard":"port"};
        // After a 90 + 45 degree turn the final direction can point back
        // toward the start. In that case shift at the first bend, so a
        // diagonal approach never needs a non-adjacent bridge.
        bool returnsTowardStart=X[heading]*X[facing]+Z[heading]*Z[facing]<0;
        if(ExtraLarge(owner.SizeRect) && !returnsTowardStart && (heading==shift || at>1)){
            if(!ExtendLane(turn,facing))return null;
        }else{
            for(int i=0;i<at;i++)points.Add(rev[i]);
            // Bridge the two anchors with one checked adjacent cell, then follow
            // the translated suffix. The original final segment keeps its heading.
            for(int i=at-1;i<rev.Count;i++){
                var dest=rev[i].GetNeighbourAlongDirection(shift,false);
                if(dest==null || points.Contains(dest))return null;
                points.Add(dest);
            }
        }
        turn.end=points[points.Count-1];
        if(turn.end.GetNeighbourAlongDirection(Dir(-X[heading],-Z[heading]),false)!=points[points.Count-2])return null;
        return Validate(turn,owner,path)?turn:null;
    }
    static bool Validate(Turn turn)=>Validate(turn,ship,shown);
    static bool Validate(Turn turn,Kingmaker.EntitySystem.Entities.StarshipEntity owner,ShipPath path){
        if(!Eligible(owner))return false;
        var nav=owner.Navigation;
        if(!(provider.GetValue(nav) is WarhammerTraversalProvider traversal) ||
           !TurnStop(nav,traversal,turn.end,turn.heading,path))return false;
        for(int i=turn.at;i<turn.waypoints.Count;i++){
            var a=turn.waypoints[i-1];var b=turn.waypoints[i];
            int d=Dir(b.XCoordinateInGrid-a.XCoordinateInGrid,b.ZCoordinateInGrid-a.ZCoordinateInGrid);
            if(d<0 || !traversal.CanTraverseShipStep(path,a,d,1,out _))return false;
        }
        return true;
    }
    // Compare the trailing edge of the turned hull to the initial bow, in
    // board coordinates. A native starboard pivot can sit one row too close.
    static int Edge(Node a,int dir,int f,bool front){
        int value=front?int.MinValue:int.MaxValue;
        foreach(var n in GridAreaHelper.GetNodes(a,rect,dir)){
            if(n==null)continue;
            int k=n.XCoordinateInGrid*X[f]+n.ZCoordinateInGrid*Z[f];
            value=front?Math.Max(value,k):Math.Min(value,k);
        }
        return value;
    }
    static void TrimQuarterTurns(Node start){
        int f=CustomGraphHelper.GuessDirection(ship.Forward);
        if(f<0 || f>3)return;
        int port=Dir(-Z[f],X[f]),starboard=Dir(Z[f],-X[f]);
        int bow=Edge(start,f,f,true);
        if(bow==int.MinValue)return;
        int left=int.MaxValue,right=int.MaxValue;
        var gaps=new Dictionary<Node,int>();
        foreach(var pair in directions){
            int d=pair.Value;
            if(d!=port && d!=starboard)continue;
            int edge=Edge(pair.Key,d,f,false);
            if(edge==int.MaxValue)continue;
            int gap=edge-bow-1;
            if(d==port)left=Math.Min(left,gap);
            else{right=Math.Min(right,gap);gaps.Add(pair.Key,gap);}
        }
        // Never mirror a hole caused by obstacles or a missing opposite turn.
        // Only correct the one-row difference caused by the even-width pivot.
        if(left==int.MaxValue || right==int.MaxValue || left-right!=1)return;
        var remove=new HashSet<Node>();
        foreach(var gap in gaps)if(gap.Value<left)remove.Add(gap.Key);
        foreach(var a in remove){centers.Remove(a);directions.Remove(a);turns.Remove(a);}
        var empty=new List<Node>();
        foreach(var item in options){
            item.Value.RemoveAll(remove.Contains);
            if(item.Value.Count==0)empty.Add(item.Key);
        }
        foreach(var n in empty)options.Remove(n);
        Log("90-degree clearance port="+left+" starboard="+right+" minimum="+left+
            " excluded routes="+remove.Count+" removed tiles="+empty.Count);
    }
    static void AddTurnChoices(ShipPath path,Node start){
        if(spent==ship.Navigation || !Eligible(ship))return;
        int facing=CustomGraphHelper.GuessDirection(ship.Forward);
        int port=0,starboard=0;
        var candidates=new List<Turn>();
        foreach(var pair in directions){
            int shift=ExtraLarge(rect)?OuterLane(facing,pair.Value):AnchorStep(facing,pair.Value);
            if(shift<0)continue;
            var t=Plan(path,start,pair.Key,facing,pair.Value,shift);
            if(t!=null && !directions.ContainsKey(t.end))candidates.Add(t);
        }
        foreach(var t in candidates){
            if(turns.ContainsKey(t.end))continue;
            turns.Add(t.end,t);
            centers.Add(t.end,AddBow(t.end,t.heading));
            directions.Add(t.end,t.heading);
            if(t.side=="port")port++;else starboard++;
        }
        Log("Turn anchors heading="+facing+" extra port="+port+" starboard="+starboard);
    }
    // Called after the game reads the source path's AP, inertia and diagonal
    // counters, before the move command captures its final destination.
    public static void ApplyTurn(ForcedPath __4){
        var t=pending;pending=null;
        if(t==null || __4==null)return;
        var nodes=__4.path;var vectors=__4.vectorPath;
        if(nodes==null || vectors==null || nodes.Count!=t.original.Count || vectors.Count!=nodes.Count){
            Log("Turn path length changed; retained original route.");return;
        }
        for(int i=0;i<nodes.Count;i++)if(nodes[i]!=t.original[i]){
            Log("Turn chain changed; retained original route.");return;
        }
        var next=new List<Vector3>(t.waypoints.Count);
        foreach(var n in t.waypoints)next.Add(n.Vector3Position);
        nodes.Capacity=Math.Max(nodes.Capacity,t.waypoints.Count);
        vectors.Capacity=Math.Max(vectors.Capacity,next.Count);
        nodes.Clear();nodes.AddRange(t.waypoints);vectors.Clear();vectors.AddRange(next);
        preview=t;previewOwner=ship.Navigation;
        Log("Turn preview "+t.side+" source="+t.source.CoordinatesInGrid+" destination="+t.end.CoordinatesInGrid+" facing="+t.heading);
    }
}
}





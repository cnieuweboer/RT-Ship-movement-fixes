using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Pathfinding;
using Warhammer.SpaceCombat.StarshipLogic.Abilities;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;
using Ram=Warhammer.SpaceCombat.StarshipLogic.Abilities.AbilityCustomStarshipRam;
using RamPath=System.Collections.Generic.Dictionary<Pathfinding.GraphNode,Warhammer.SpaceCombat.StarshipLogic.Abilities.CustomPathNode>;

namespace LargeShipGridFix {
public static partial class Grid {
    // Each cast owns its path. Keep the impact pivot separate from the clicked unit.
    static readonly ConditionalWeakTable<RamPath,Node> ramEnds=new ConditionalWeakTable<RamPath,Node>();
    static FieldInfo ramTarget;
    static bool ramReady;
    static void InstallRam(Harmony h){
        try{
            var iterator=typeof(Ram).GetNestedType("<Deliver>d__17",BindingFlags.NonPublic);
            ramTarget=AccessTools.Field(iterator,"<targetNode>5__3")??throw new MissingFieldException("ram target");
            h.Patch(AccessTools.Method(iterator,"MoveNext"),transpiler:Hook("RamDelivery"));
            h.Patch(AccessTools.Method(typeof(Ram),"GetCustomPath"),postfix:Hook("RamPreview"));
            h.Patch(AccessTools.Method(typeof(Ram),"GetPathData"),transpiler:Hook("RamScan"));
            ramReady=true;
        }catch(Exception e){Log("Voidship Ram disabled. "+e);}
    }

    // Only the unit probe changes. Native movement budget, diagonal cost,
    // minimum distance, target validation and damage still use one path.
    public static IEnumerable<CodeInstruction> RamScan(IEnumerable<CodeInstruction> instructions){
        int count=0;
        foreach(var i in instructions){
            if(i.operand is MethodInfo m && m.Name=="TryGetUnit" && m.DeclaringType==typeof(CustomGridNodeBaseExtensions)){
                count++;
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Ldloc_S,(byte)6); // direction in this Code.dll
                yield return new CodeInstruction(OpCodes.Ldloc_0);
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("RamContact"));
            }else yield return i;
        }
        if(count!=1)throw new InvalidOperationException("Ram probe changed");
    }
    public static IEnumerable<CodeInstruction> RamDelivery(IEnumerable<CodeInstruction> instructions){
        int count=0;
        foreach(var i in instructions){
            if(i.operand is MethodInfo m && m.Name=="ContainsKey" && m.DeclaringType==typeof(RamPath)){
                count++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldflda,ramTarget);
                yield return new CodeInstruction(OpCodes.Call,typeof(Grid).GetMethod("RamPivot"));
            }else yield return i;
        }
        if(count!=1)throw new InvalidOperationException("Ram delivery changed");
    }
    public static bool RamPivot(RamPath path,GraphNode clicked,ref Node target){
        if(!ramEnds.TryGetValue(path,out var pivot))return path.ContainsKey(clicked);
        target=pivot;
        return path.ContainsKey(pivot);
    }

    // Sweep the actual rotated footprint. A diagonal step also enters cells
    // along the stair-stepped edges. Stop if any leading lane leaves the map.
    static List<Node> RamEdge(Node pivot,StarshipEntity ship,int d){
        var old=pivot.GetNeighbourAlongDirection(Dir(-X[d],-Z[d]),false);
        if(old==null)return null;
        var hull=new HashSet<Node>();
        foreach(var n in GridAreaHelper.GetNodes(old,ship.SizeRect,d)){
            if(n==null)return null;
            hull.Add(n);
        }
        var edge=new List<Node>();
        foreach(var n in hull){
            var cell=n.GetNeighbourAlongDirection(d,false);
            if(cell==null)return null;
            if(hull.Contains(cell))continue;
            if(n.GetNeighbourAlongDirection(d,true)!=cell)return null;
            edge.Add(cell);
        }
        return edge.Count==0?null:edge;
    }

    public static bool RamContact(Node pivot,out BaseUnitEntity unit,StarshipEntity ship,int d,RamPath path){
        if(!ramReady || !Eligible(ship))return pivot.TryGetUnit(out unit);
        unit=null;
        try{
            var edge=RamEdge(pivot,ship,d);
            if(edge==null)return true; // solid stop without a target
            int lo=int.MaxValue,hi=int.MinValue;
            foreach(var n in edge){
                int side=n.XCoordinateInGrid*Z[d]-n.ZCoordinateInGrid*X[d];
                lo=Math.Min(lo,side);hi=Math.Max(hi,side);
            }
            int best=int.MaxValue;
            foreach(var n in edge){
                if(!n.TryGetUnit(out var other) || other==null || other==ship ||
                   (other is StarshipEntity s && s.IsSoftUnit))continue;
                // One impact only. Friendly blockers take precedence, then
                // nearest to center, then a consistent ship-relative tie break.
                if(!(other is StarshipEntity enemy) || !enemy.IsEnemy(ship)){unit=other;return true;}
                int offset=2*(n.XCoordinateInGrid*Z[d]-n.ZCoordinateInGrid*X[d])-lo-hi;
                int score=2*Math.Abs(offset)+(offset>0?1:0);
                if(score<best){best=score;unit=other;}
            }
            if(unit==null)return false;
            // Deliver needs the previous step as its post-impact stop.
            if(path.Count==0)unit=null;
            else ramEnds.Add(path,pivot);
            return true;
        }catch(Exception e){Fail(e);unit=null;return true;}
    }

    public static void RamPreview(StarshipEntity __0,ref RamPath __result){
        if(!ramReady || !Eligible(__0) || __result==null)return;
        try{
            var display=new RamPath();
            foreach(var step in __result.Values){
                var edge=RamEdge((Node)step.Node,__0,step.Direction);
                if(edge==null)continue;
                foreach(var cell in edge)
                    display[cell]=new CustomPathNode{Node=cell,Direction=step.Direction,Marker=step.Marker};
            }
            foreach(var n in display.Values){
                int d=n.Direction;
                var prev=((Node)n.Node).GetNeighbourAlongDirection(Dir(-X[d],-Z[d]),false);
                if(prev!=null && display.TryGetValue(prev,out var parent))n.Parent=parent;
            }
            __result=display;
        }catch(Exception e){Fail(e);}
    }
}
}


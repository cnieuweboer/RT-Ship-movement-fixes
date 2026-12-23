using System;
using System.Collections.Generic;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Designers;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Networking;
using Kingmaker.Pathfinding;
using Kingmaker.View.Spawners;
using Kingmaker.Mechanics.Entities;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;

namespace LargeShipGridFix {
public static partial class Grid {
    const string PirateEscort="ca2239e8737940f9bf106961ef6f490d";
    const string GuardEscort="0c893e03a8a34415a4eeb59d7fc2e34a";
    static bool escortReady;
    static void InstallEscorts(Harmony h){
        h.Patch(AccessTools.Method(typeof(UnitSpawnerBase),"Spawn",Type.EmptyTypes),
                postfix:Hook("SeparateEscortSpawn"));
        escortReady=true;
    }

    // Only a freshly spawned reward ship may move. A restored unit is not a new spawn.
    public static void SeparateEscortSpawn(AbstractUnitEntity __result){
        if(!(__result is StarshipEntity ship) || !master || !escortReady || !settings.SeparateEscorts)return;
        try{
            string id=ship.Blueprint.AssetGuid;
            if(id!=GuardEscort && id!=PirateEscort)return;
            if(PhotonManager.Lobby!=null && PhotonManager.Lobby.IsPlaying)return;
            var player=Game.Instance?.Player;
            var flagship=player?.PlayerShip;
            if(flagship==null || ship==flagship)return;
            string other=id==GuardEscort?PirateEscort:GuardEscort;
            // Use the same scene references as AutoJoinSpaceCombatController. The first
            // escort can already exist before the grid blocker has registered it.
            foreach(var reference in player.ActivatedSpawners){
                var spawner=GameHelper.GetUnitSpawner(reference);
                if(spawner==null || !(spawner.SpawnedUnit is StarshipEntity first) ||
                   first==ship || first.IsDisposed || first.Blueprint.AssetGuid!=other)continue;
                PlaceEscort(ship,first,flagship);
                return;
            }
            Log("Escort spawn: "+ship.Blueprint.name+" has no other colony escort yet.");
        }catch(Exception e){Log("Escort placement failed: "+e);}
    }

    static int CellDistance(Node a,Node b)=>Math.Max(Math.Abs(a.XCoordinateInGrid-b.XCoordinateInGrid),
                                                      Math.Abs(a.ZCoordinateInGrid-b.ZCoordinateInGrid));
    static int HullDistance(HashSet<Node> a,HashSet<Node> b){
        int distance=int.MaxValue;
        foreach(var x in a)foreach(var y in b)distance=Math.Min(distance,CellDistance(x,y));
        return distance;
    }
    static bool EmptyGap(CustomGridGraph graph,HashSet<Node> a,HashSet<Node> b,HashSet<Node> occupied){
        foreach(var x in a)foreach(var y in b){
            if(CellDistance(x,y)!=2)continue;
            var mid=graph.GetNode((x.XCoordinateInGrid+y.XCoordinateInGrid)/2,
                                  (x.ZCoordinateInGrid+y.ZCoordinateInGrid)/2);
            if(mid==null || !mid.Walkable || occupied.Contains(mid))return false;
        }
        return true;
    }
    static void PlaceEscort(StarshipEntity ship,StarshipEntity first,StarshipEntity flagship){
        var origin=At(ship.Position);
        var anchor=At(first.Position);
        var player=At(flagship.Position);
        if(origin==null || anchor==null || player==null || !(origin.Graph is CustomGridGraph graph) ||
           anchor.Graph!=graph || player.Graph!=graph){Log("Escort spawn: grid unavailable.");return;}
        int heading=CustomGraphHelper.GuessDirection(ship.Forward);
        var current=HullAt(ship,origin,heading);
        var fixedHull=HullAt(first,anchor,CustomGraphHelper.GuessDirection(first.Forward));
        if(!current.Overlaps(fixedHull)){Log("Escort spawn: colony hulls already separate.");return;}
        var occupied=HullAt(flagship,player,CustomGraphHelper.GuessDirection(flagship.Forward));
        occupied.UnionWith(fixedHull);
        foreach(var unit in Game.Instance.State.AllAwakeUnits){
            if(!(unit is StarshipEntity other) || other==ship || other==first || other==flagship ||
               other.IsDisposed || other.IsDead)continue;
            occupied.UnionWith(HullAt(other,At(other.Position),CustomGraphHelper.GuessDirection(other.Forward)));
        }
        int side=SideOf(heading,1);
        int sx=X[side],sz=Z[side];
        if((anchor.XCoordinateInGrid-player.XCoordinateInGrid)*sx+
           (anchor.ZCoordinateInGrid-player.ZCoordinateInGrid)*sz<0){sx=-sx;sz=-sz;}
        Node best=null;
        int bestScore=int.MaxValue;
        // Score offsets relative to the stationary hull. A distance of two leaves
        // one clear tile between the nearest occupied cells, including diagonals.
        for(int x=-4;x<=4;x++)for(int z=-4;z<=4;z++){
            var n=graph.GetNode(anchor.XCoordinateInGrid+x,anchor.ZCoordinateInGrid+z);
            if(n==null || n==origin || !GridAreaHelper.IsFootprintWalkable(n,ship.SizeRect,heading) ||
               !ship.Navigation.CanStand(n,heading))continue;
            var hull=HullAt(ship,n,heading);
            if(hull.Count!=current.Count || hull.Overlaps(occupied))continue;
            int distance=HullDistance(hull,fixedHull);
            int lateral=x*sx+z*sz;
            int drift=Math.Abs(x*sz-z*sx);
            int gapCost=distance==2 ? (EmptyGap(graph,hull,fixedHull,occupied)?0:200)
                                    : distance==1?300:100*(distance-2);
            int score=gapCost+
                      (lateral>0?0:lateral==0?60:80)+10*drift+Math.Abs(x)+Math.Abs(z);
            if(score<bestScore){best=n;bestScore=score;}
        }
        if(best==null){Log("Escort spawn: no safe nearby position. Kept original spawn.");return;}
        ship.Position=best.Vector3Position;
        ship.SpawnPosition=ship.Position;
        ship.View?.ForcePlaceAboveGround();
        Log("Escort spawn: moved "+ship.Blueprint.name+" from "+origin.CoordinatesInGrid+
            " to "+best.CoordinatesInGrid+" beside "+anchor.CoordinatesInGrid+" flagship="+player.CoordinatesInGrid+
            " gap="+(HullDistance(HullAt(ship,best,heading),fixedHull)-1));
    }
}
}

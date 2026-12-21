using System;
using System.Collections.Generic;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Controllers.Clicks;
using Kingmaker.Controllers.Clicks.Handlers;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Kingmaker.UI.PathRenderer;
using Kingmaker.UI.SurfaceCombatHUD;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.Utility;
using Kingmaker.View.Mechanics;
using UnityEngine;
using UnityEngine.EventSystems;
using Kingmaker.Code.UI.MVVM.View.Overtips.Unit.OvertipSpaceShipUnit;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;

namespace LargeShipGridFix {
public static partial class Grid {
    static Node PointerTile(PointerController pointer,Vector2 mouse,AbilityData a,out Vector3 point){
        point=default;
        var camera=sideCamera(pointer);
        var origin=GunNode(a.Caster.Position);
        if(!camera || origin==null)return null;
        var ray=camera.ScreenPointToRay(mouse);
        var plane=new Plane(Vector3.up,origin.Vector3Position);
        if(!plane.Raycast(ray,out float distance))return null;
        point=ray.GetPoint(distance);
        return GunNode(point);
    }
    static Func<PointerController,Camera> sideCamera;
    static void InstallSideTrace(Harmony h){
        try{
            sideCamera=(Func<PointerController,Camera>)Delegate.CreateDelegate(typeof(Func<PointerController,Camera>),AccessTools.PropertyGetter(typeof(PointerController),"MainCamera"));
            h.Patch(AccessTools.Method(typeof(PointerController),"SelectClickObject"),postfix:Hook("TraceNativePick"));
            h.Patch(AccessTools.Method(typeof(EventSystem),"RaycastAll"),postfix:Hook("TraceNativeUI"));
            Log("Broadside native pointer diagnostics ready");
        }catch(Exception e){TraceFault(e);}
    }
    public static void TraceNativeUI(PointerEventData __0,List<RaycastResult> __1){
        try{
            if(!enabled || __1==null || __1.Count==0 || !Input.GetMouseButtonDown(0))return;
            var a=ActiveGun();
            if(Watching(a))ReportGun(a.StarshipWeaponSlot,"UI under pointer="+__1[0].gameObject?.name,true);
        }catch(Exception e){TraceFault(e);}
    }
    // Read native selection after the game has finished. No ref arguments or replacement targets.
    public static void TraceNativePick(PointerController __instance,Vector2 __0,GameObject __1,Vector3 __2,IClickEventHandler __3){
        try{
            if(!enabled || !Input.GetMouseButtonDown(0))return;
            var a=ActiveGun();if(!Watching(a))return;
            var slot=a.StarshipWeaponSlot;
            var tile=PointerTile(__instance,__0,a,out _);
            ReportGun(slot,"mouse down grid="+Cell(tile)+" object="+(__1?__1.name:"none")+
                " handler="+(__3?.GetType().Name??"none")+" nativeTile="+(__1?Cell(GunNode(__2)):"none"),true);
            if(tile==null)return;
            foreach(var u in tile.GetAllUnits()??Array.Empty<BaseUnitEntity>()){
                if(!(u is StarshipEntity s) || s.IsDisposed)continue;
                var personal=s.GetOptional<Kingmaker.UnitLogic.Parts.UnitPartPersonalEnemy>();
                ReportGun(slot,"occupant "+Hull(slot,s)+" enemy="+s.IsEnemy(a.Caster)+
                    " reverseEnemy="+a.Caster.IsEnemy(s)+" dead="+s.IsDead+" view="+(bool)s.View+
                    " directlyAttackable="+s.CanBeAttackedDirectly+" personalTargetable="+
                    (personal==null?"n/a":personal.IsCurrentlyTargetable.ToString()));
            }
        }catch(Exception e){TraceFault(e);}
    }
}
}

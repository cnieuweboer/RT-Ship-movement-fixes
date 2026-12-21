using Kingmaker.UI.PathRenderer;
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Controllers.Clicks.Handlers;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Kingmaker.UI.SurfaceCombatHUD;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.Utility;
using UnityEngine;
using Warhammer.SpaceCombat.Blueprints.Slots;
using Slot=Warhammer.SpaceCombat.StarshipLogic.Weapon.WeaponSlot;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;
namespace LargeShipGridFix {
public static partial class Grid {
    static readonly Dictionary<Slot,HashSet<Node>> previews=new Dictionary<Slot,HashSet<Node>>();
    static readonly HashSet<string> traceSeen=new HashSet<string>();
    static int traceTick,traceCount;
    static bool traceFault;
    static void ClearBroadsideTrace(){ traceSlot=null;traceRaw=null;traceMarker=null;previews.Clear();traceSeen.Clear();traceCount=0; }
    static void InstallBroadsideTrace(Harmony h){
        int count=0;
        void Observe(Func<System.Reflection.MethodInfo> find,string hook,bool prefix=false){
            try{
                if(prefix)h.Patch(find(),prefix:Hook(hook));
                else h.Patch(find(),postfix:Hook(hook));
                count++;
            }catch(Exception e){Log("Broadside hook failed "+hook+" "+e.GetBaseException().Message);}
        }
        var type=typeof(ClickWithSelectedAbilityHandler);
        Observe(()=>AccessTools.Method(type,"OnClick"),"TraceShot",true);
        Observe(()=>AccessTools.GetDeclaredMethods(typeof(AbilityData)).Single(m=>m.Name=="CanTargetFromNode" && m.GetParameters().Length==7),"TraceCheck");
        Observe(()=>AccessTools.Method(typeof(AbilityData),"CanTarget",new[]{typeof(TargetWrapper),typeof(AbilityData.UnavailabilityReasonType?).MakeByRefType()}),"TraceDecision");
        Observe(()=>AccessTools.Method(type,"GetTarget"),"TraceAim");
        Log("Broadside diagnostics hooks="+count+"/4");
    }
    static void TraceFault(Exception e){if(!traceFault){traceFault=true;Log("Broadside diagnostics error "+e);}}
    static bool Side(Slot slot){
        return enabled && slot!=null && (slot.Type==WeaponSlotType.Port || slot.Type==WeaponSlotType.Starboard)
            && slot.Owner is StarshipEntity s && Eligible(s) && Game.Instance.IsSpaceCombat;
    }
    static AbilityData ActiveGun()=>enabled ? Game.Instance?.CursorController?.SelectedAbility as AbilityData : null;
    static bool Watching(AbilityData a)=>enabled && a!=null && Game.Instance?.IsSpaceCombat==true && ActiveGun()!=null && Side(a.StarshipWeaponSlot) && ActiveGun()?.StarshipWeaponSlot==a.StarshipWeaponSlot;
    static string Cell(Node n)=>n==null?"-":n.XCoordinateInGrid+","+n.ZCoordinateInGrid;
    static Node GunNode(Vector3 p)=>GridAreaHelper.GetNearestNodeXZUnwalkable(p);
    static void ReportGun(Slot slot,string msg,bool click=false){
        int now=Environment.TickCount;
        if(unchecked((uint)(now-traceTick))>=5000){traceTick=now;traceCount=0;traceSeen.Clear();}
        string line=slot.Type+" "+slot.Weapon?.Blueprint.name+" "+msg;
        if(click){traceSeen.Clear();traceCount=0;traceTick=now;}
        else if(traceCount>=40 || !traceSeen.Add(line))return;
        traceCount++;
        Log("Broadside "+line);
    }
    static string Hull(Slot slot,MechanicEntity u){
        if(u==null)return "none";
        var cells=new List<string>();var inside=new List<string>();
        previews.TryGetValue(slot,out var area);
        foreach(var n in GridAreaHelper.GetOccupiedNodes(u)){
            cells.Add(Cell(n));if(area!=null && area.Contains(n))inside.Add(Cell(n));
        }
        return u+" cells=["+string.Join(";",cells)+"] inLastArc="+(area==null?"unknown":"["+string.Join(";",inside)+"]");
    }
    static string AimInfo(Slot slot,TargetWrapper t)=>t==null?"null":"point="+Cell(GunNode(t.Point))+" target="+Hull(slot,t.Entity);
    static void TraceArea(Slot slot,HashSet<Node> area){
        try{
            if(!Side(slot)||area==null)return;
            if(previews.TryGetValue(slot,out var old) && old.SetEquals(area))return;
            previews[slot]=new HashSet<Node>(area);
            ReportGun(slot,"preview tiles="+area.Count+" owner="+Hull(slot,slot.Owner));
        }catch(Exception e){TraceFault(e);}
    }
    static void TraceArcResult(Slot slot,TargetWrapper t,bool ok){
        try{if(Side(slot) && ActiveGun()?.StarshipWeaponSlot==slot)ReportGun(slot,"arcAllowed="+ok+" "+AimInfo(slot,t));}
        catch(Exception e){TraceFault(e);}
    }
    static void TracePointer(Slot slot,Vector3 pos,string label,bool click){
        var raw=GunNode(pos);
        ReportGun(slot,label+" raw="+Cell(raw)+" owner="+Hull(slot,slot.Owner),click);
        if(raw==null || !(raw.Graph is CustomGridGraph graph))return;
        var seen=new HashSet<BaseUnitEntity>();
        for(int x=-1;x<=1;x++)for(int z=-1;z<=1;z++){
            var n=graph.GetNode(raw.XCoordinateInGrid+x,raw.ZCoordinateInGrid+z);
            if(n==null)continue;
            foreach(var u in n.GetAllUnits()??Array.Empty<BaseUnitEntity>())
                if(u!=null && u!=slot.Owner && seen.Add(u))ReportGun(slot,"near pointer "+Hull(slot,u));
        }
    }
    static Node traceRaw,traceMarker;
    static Slot traceSlot;
    static int traceFrame;
    static void TraceMarker(PointerCellDecal decal){
        try{
            var a=ActiveGun();
            if(!Watching(a)||!decal||!decal.gameObject.activeInHierarchy){traceSlot=null;return;}
            var pos=Game.Instance.ClickEventsController.WorldPosition;
            var raw=GunNode(pos);var marker=GunNode(decal.transform.position);
            if(traceSlot==a.StarshipWeaponSlot && traceRaw==raw && traceMarker==marker && Time.frameCount-traceFrame<120)return;
            traceFrame=Time.frameCount;traceRaw=raw;traceMarker=marker;traceSlot=a.StarshipWeaponSlot;
            TracePointer(traceSlot,pos,"marker="+Cell(marker),false);
        }catch(Exception e){TraceFault(e);}
    }
    public static void TraceShot(GameObject __0,Vector3 __1,int __2){
        try{var a=ActiveGun();if(Watching(a))TracePointer(a.StarshipWeaponSlot,__1,"click button="+__2+" hit="+__0?.name,true);}
        catch(Exception e){TraceFault(e);}
    }
    public static void TraceAim(GameObject __0,Vector3 __1,AbilityData __2,TargetWrapper __result){
        try{if(Watching(__2))ReportGun(__2.StarshipWeaponSlot,"resolved "+__2.Blueprint.name+" raw="+Cell(GunNode(__1))+" hit="+__0?.name+" "+AimInfo(__2.StarshipWeaponSlot,__result));}
        catch(Exception e){TraceFault(e);}
    }
    public static void TraceCheck(AbilityData __instance,Node __0,Node __1,TargetWrapper __2,int __3,AbilityData.UnavailabilityReasonType? __5,bool __result){
        try{if(Watching(__instance))ReportGun(__instance.StarshipWeaponSlot,"nodeAllowed="+__result+" reason="+__5+" source="+Cell(__0)+" hint="+Cell(__1)+" distance="+__3+" range="+__instance.MinRangeCells+".."+__instance.RangeCells+" "+AimInfo(__instance.StarshipWeaponSlot,__2));}
        catch(Exception e){TraceFault(e);}
    }
    public static void TraceDecision(AbilityData __instance,TargetWrapper __0,AbilityData.UnavailabilityReasonType? __1,bool __result){
        try{if(Watching(__instance))ReportGun(__instance.StarshipWeaponSlot,"canTarget="+__result+" reason="+__1+" "+AimInfo(__instance.StarshipWeaponSlot,__0));}
        catch(Exception e){TraceFault(e);}
    }
}
}




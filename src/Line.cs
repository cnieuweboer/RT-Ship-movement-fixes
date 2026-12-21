using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Pathfinding;
using Kingmaker.UI.PathRenderer;
using Kingmaker.UI.SurfaceCombatHUD;
using Pathfinding;
using Unity.Collections;
using UnityEngine;
using Node=Kingmaker.Pathfinding.CustomGridNodeBase;

namespace LargeShipGridFix {
public static partial class Grid {
    sealed class LinePlan {
        internal Vector3[] pivots,offsets;
    }
    static readonly ConditionalWeakTable<PathServiceRequest,LinePlan> lines=new ConditionalWeakTable<PathServiceRequest,LinePlan>();
    [ThreadStatic] static LinePlan buildingLine;
    static FieldInfo scheduledLine,lineRequest,lineMesh,lineBuffer;
    static bool loggedLine,lineError;

    static FieldInfo LineField(Type type,string name){
        return AccessTools.Field(type,name)??throw new MissingFieldException(type.FullName,name);
    }
    static void InstallLine(Harmony h){
        try{
            scheduledLine=LineField(typeof(PathService),"m_ScheduledBuildJobData");
            var data=Nullable.GetUnderlyingType(scheduledLine.FieldType);
            lineRequest=LineField(data,"request");
            lineMesh=LineField(data,"proceduralMesh");
            lineBuffer=LineField(lineMesh.FieldType,"vertexBuffer");
            if(lineBuffer.FieldType!=typeof(NativeList<LineVertex>))throw new InvalidOperationException("Unexpected path vertex format");
            h.Patch(AccessTools.Method(typeof(PathService),"ConsumeBuildJobsResults"),prefix:Hook("CenterLine"));
            h.Patch(AccessTools.Method(typeof(PathService),"SetPendingRequest"),prefix:Hook("QueueLine"));
            h.Patch(AccessTools.Method(typeof(UnitPathManager),"SetupActivePath"),prefix:Hook("BeginLine"),finalizer:Hook("EndLine"));
        }catch(Exception e){LineFailure(e);}
    }
    static void LineFailure(Exception e){
        if(!lineError)Log("Using native preview line. "+e.GetBaseException());
        lineError=true;
    }

    // On a diagonal-to-cardinal port turn the anchor switch cancels
    // one component of the preceding diagonal. The game still needs both
    // steps for confirmation. Only the renderer gets the direct segment.
    static int LineStep(List<GraphNode> route,int index){
        if(!(route[index-1] is Node a) || !(route[index] is Node b))return -1;
        return Dir(b.XCoordinateInGrid-a.XCoordinateInGrid,b.ZCoordinateInGrid-a.ZCoordinateInGrid);
    }
    static List<GraphNode> DisplayTurn(List<GraphNode> route,int facing,out int heading){
        heading=-1;
        if(facing<4 || facing>7 || route.Count<3)return route;
        int end=LineStep(route,route.Count-1);
        if(end<0 || end>3 || X[facing]*X[end]+Z[facing]*Z[end]!=1)return route;
        int shift=AnchorStep(facing,end);
        int at=1;
        while(at<route.Count && LineStep(route,at)==facing)at++;
        if(shift<0){
            // With a single incoming diagonal, the two centered axes meet
            // at the starting bow. Use the arrival offset from waypoint 1
            // so the first leg advances instead of collapsing to a point.
            if(at!=2)return route;
            for(int i=at;i<route.Count;i++)if(LineStep(route,i)!=end)return route;
            heading=end;
            return route;
        }
        if(X[facing]+X[shift]!=X[end] || Z[facing]+Z[shift]!=Z[end])return route;
        if(at>=route.Count-1 || LineStep(route,at)!=shift)return route;
        for(int i=at+1;i<route.Count;i++)if(LineStep(route,i)!=end)return route;
        var copy=new List<GraphNode>(route);
        // If the turn starts immediately, combine the switch with the
        // first outgoing step instead. Keep the actual arrival heading.
        copy.RemoveAt(at>1?at-1:at);
        heading=end;
        return copy;
    }

    // Snapshot while the renderer still knows the owner. Never retain or
    // change the game's path lists, which are also used for confirmation.
    public static void BeginLine(ref List<GraphNode> __0,object __3){
        buildingLine=null;
        try{
            if(lineError || __0==null || __0.Count<2)return;
            var s=Game.Instance?.Player?.PlayerShip;
            if(!Eligible(s) || s.SizeRect.Width!=2 || !Game.Instance.IsSpaceCombat ||
               Game.Instance.TurnController.CurrentUnit!=s || Game.Instance.CursorController.SelectedAbility!=null ||
               __3==null || !ReferenceEquals(__3,s.MovementAgent))return;
            int d=CustomGraphHelper.GuessDirection(s.Forward);
            int arrival=-1;
            var route=s.SizeRect.Height==4?DisplayTurn(__0,d,out arrival):__0;
            var p=new LinePlan{pivots=new Vector3[route.Count],offsets=new Vector3[route.Count]};
            Node prev=null;
            for(int i=0;i<route.Count;i++){
                if(!(route[i] is Node n))return;
                if(prev!=null)d=arrival>=0?arrival:Dir(n.XCoordinateInGrid-prev.XCoordinateInGrid,n.ZCoordinateInGrid-prev.ZCoordinateInGrid);
                if(d<0 || d>7)return;
                p.pivots[i]=n.Vector3Position;
                var delta=Bow(n,d,s.SizeRect,false)-p.pivots[i];
                delta.y=0;
                p.offsets[i]=delta;
                prev=n;
            }
            if(s.SizeRect.Height==4 && arrival<0)CenterRuns(p);
            buildingLine=p;
            __0=route;
        }catch(Exception e){LineFailure(e);}
    }
    public static void EndLine(){buildingLine=null;}
    public static void QueueLine(PathServiceRequest __0){
        if(__0==null)return;
        // Requests are pooled and jobs may complete a frame later.
        lines.Remove(__0);
        if(buildingLine!=null)lines.Add(__0,buildingLine);
    }

    // Intersect the centerlines of consecutive runs. Applying a new bow
    // offset only after the corner makes the arrival leg hook sideways.
    static float CrossXZ(Vector3 a,Vector3 b){return a.x*b.z-a.z*b.x;}
    static void CenterRuns(LinePlan plan){
        var nodes=plan.pivots;
        var offsets=plan.offsets;
        int last=nodes.Length-1,start=0;
        var incoming=nodes[1]-nodes[0];
        for(int i=1;i<=last;i++){
            if(i<last){
                var outgoing=nodes[i+1]-nodes[i];
                float det=CrossXZ(incoming,outgoing);
                if(Math.Abs(det)<.0001f)continue;
                // The first and last straight lines must pass through the
                // actual start and arrival markers, including immediate turns.
                var a=start==0?offsets[0]:offsets[i];
                var b=offsets[i+1];
                var corner=a+incoming*(CrossXZ(b-a,outgoing)/det);
                corner.y=0;
                offsets[i]=corner;
                incoming=outgoing;
            }
            // Distribute the change along the entire run. This preserves the
            // game's rounded corners and keeps each diagonal collinear.
            for(int j=start+1;j<i;j++){
                float t=(float)(j-start)/(i-start);
                offsets[j]=offsets[start]*(1f-t)+offsets[i]*t;
            }
            start=i;
        }
    }

    // Project the curved strip's midpoint onto the nearest route segment.
    // Blend offsets at bends, keeping the endpoints exactly on the bow.
    static Vector3 LineOffset(Vector3 point,Vector3[] nodes,Vector3[] offsets){
        float best=float.MaxValue;int joint=0;
        var result=Vector3.zero;
        for(int i=1;i<nodes.Length;i++){
            var a=nodes[i-1];var v=nodes[i]-a;
            float length=v.x*v.x+v.z*v.z;
            if(length<=0)continue;
            float t=Math.Max(0f,Math.Min(1f,((point.x-a.x)*v.x+(point.z-a.z)*v.z)/length));
            float dist=Dist(point,a+v*t);
            if(dist>=best)continue;
            best=dist;joint=t<.5f?i-1:i;
            result=offsets[i-1]*(1f-t)+offsets[i]*t;
        }
        // A rounded corner lies partly on each leg. Use both components so
        // switching the nearest segment cannot produce a notch in the strip.
        if(joint>0 && joint+1<nodes.Length){
            var back=nodes[joint-1]-nodes[joint];
            var ahead=nodes[joint+1]-nodes[joint];
            float det=CrossXZ(back,ahead);
            if(Math.Abs(det)>.0001f){
                var rel=point-nodes[joint];
                float u=CrossXZ(rel,ahead)/det,v=CrossXZ(back,rel)/det;
                if(u>=0 && v>=0 && u+v<=1)
                    return offsets[joint]*(1-u-v)+offsets[joint-1]*u+offsets[joint+1]*v;
            }
        }
        return result;
    }

    // PathService.Update completes its job before this call, then uploads
    // and disposes the buffer. Only change paired strip positions here.
    public static void CenterLine(PathService __instance){
        if(lineError || !enabled)return;
        try{
            var data=scheduledLine.GetValue(__instance);
            if(data==null || !(lineRequest.GetValue(data) is PathServiceRequest request) ||
               !lines.TryGetValue(request,out var p))return;
            lines.Remove(request);
            var vertices=(NativeList<LineVertex>)lineBuffer.GetValue(lineMesh.GetValue(data));
            int count=vertices.Length;
            if(count<4 || count%2!=0)return;
            var origin=request.positionOffset;
            origin.y=0;
            var shifts=new Vector3[count/2];
            for(int i=0;i<count;i+=2){
                Vector3 a=vertices[i].position,b=vertices[i+1].position;
                var mid=(a+b)*.5f-origin;
                shifts[i/2]=LineOffset(mid,p.pivots,p.offsets)-origin;
            }
            for(int i=0;i<count;i++){
                var vertex=vertices[i];var shift=shifts[i/2];
                vertex.position.x+=shift.x;vertex.position.z+=shift.z;
                vertices[i]=vertex;
            }
            if(!loggedLine){
                loggedLine=true;
                Log("Centered two-wide preview line. Nodes="+p.pivots.Length+" vertices="+count);
            }
        }catch(Exception e){LineFailure(e);}
    }
}
}

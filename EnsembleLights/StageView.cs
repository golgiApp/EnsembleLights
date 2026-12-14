using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace EnsembleLights {
    internal sealed class StageView : IStageView {
        private readonly IGameGui gui;
        private readonly Projector projector = new Projector();
        private readonly Dictionary<Vector3,Vector2> exactCache = new Dictionary<Vector3,Vector2>(8192);
        private ImDrawListPtr list;
        private Vector3 origin, right, forward;
        private float scale;
        public float PixelsPerMeter { get; private set; }
        public bool Fast { get { return projector.Valid; } }
        public StageView(IGameGui gui) { this.gui=gui; }

        private bool Exact(Vector3 point,out Vector2 projected) {
            bool inside;
            var world=origin+right*point.X+forward*point.Z+Vector3.UnitY*point.Y*scale;
            return gui.WorldToScreen(world,out projected,out inside);
        }
        public void Begin(Vector3 center,float yaw,float size) {
            exactCache.Clear(); origin=center;
            float sin=(float)Math.Sin(yaw), cos=(float)Math.Cos(yaw);
            forward=new Vector3(sin,0,cos)*size; right=new Vector3(cos,0,-sin)*size;
            scale=size; list=ImGui.GetBackgroundDrawList();
            projector.Calibrate(Exact);
            // Line widths are given in metres; measure the screen size of one metre at the middle of the rig.
            Vector2 a,b;
            PixelsPerMeter = Project(new Vector3(-.5f,4,-2.5f),out a) && Project(new Vector3(.5f,4,-2.5f),out b) ? Vector2.Distance(a,b) : 0;
        }
        public bool Project(Vector3 point,out Vector2 projected) {
            if(projector.Valid) return projector.Project(point,out projected);
            // Fallback when the camera is inside or behind the rig: exact game projection, cached per frame.
            if(!exactCache.TryGetValue(point,out projected)){
                if(!Exact(point,out projected)) projected=new Vector2(float.NaN);
                exactCache[point]=projected;
            }
            return !float.IsNaN(projected.X);
        }
        public void Face(Vector2 a,Vector2 b,Vector2 c,uint color) {
            if((b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X)<0)list.AddTriangleFilled(a,c,b,color);
            else list.AddTriangleFilled(a,b,c,color);
        }
        public void Line(Vector2 a,Vector2 b,uint color,float width){ list.AddLine(a,b,color,width); }
        public void Glow(Vector2 center,float radius,uint color){
            // Three stacked discs approximate a soft falloff without additive blending.
            uint alpha=color>>24, rgb=color&0xFFFFFFu;
            for(int i=0;i<3;i++){
                float f=1-i*.32f;
                list.AddCircleFilled(center,radius*f,rgb|(uint)(alpha*(.35f+i*.25f))<<24,18);
            }
        }
    }
}

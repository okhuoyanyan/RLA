using System.Windows.Media;
using System.Windows.Media.Media3D;
using EarLab.Dsp;

namespace EarLab.App.Controls;

public sealed partial class Room3DPreview
{
    // 统一的回转体网格用于架管、转轴、振膜和麦克风。
    private void Axial(Point3D a, Point3D b, double r1, double r2, Color color)
    {
        Vector3D axis = b - a;
        if (axis.LengthSquared < 1e-9) return;
        axis.Normalize();
        Vector3D side = Vector3D.CrossProduct(axis, Math.Abs(axis.Y) > 0.8 ? new(1,0,0) : new(0,1,0));
        side.Normalize();
        var up = Vector3D.CrossProduct(axis, side);
        var mesh = new MeshGeometry3D();
        for (int i = 0; i <= 32; i++)
        {
            double t = i * Math.PI / 16;
            var v = Math.Cos(t) * side + Math.Sin(t) * up;
            mesh.Positions.Add(a + v * r1);
            mesh.Positions.Add(b + v * r2);
            if (i == 0) continue;
            int j = i * 2;
            foreach (int k in new[] { j-2,j,j+1, j-2,j+1,j-1, 1,j-1,j+1, 0,j,j-2 }) mesh.TriangleIndices.Add(k);
        }
        var mat = MakeMat(color);
        _scene.Children.Add(new GeometryModel3D(mesh, mat) { BackMaterial = mat });
    }

    private void AddSeat(RoomVertex p)
    {
        Color baseColor = Color.FromRgb(53,83,115), pad = Color.FromRgb(74,110,146);
        void Cushion(double x, double y, double z, double w, double h, double d, Color color)
        {
            var mesh = new MeshGeometry3D();
            // 超椭球的扁平面与圆角，比立方体更接近软包座垫。
            double Round(double t) => Math.CopySign(Math.Pow(Math.Abs(t), 0.24), t);
            for (int j = 0; j <= 16; j++)
            {
                double v = (j-8) * Math.PI / 16;
                for (int i = 0; i <= 32; i++)
                {
                    double u = i * Math.PI / 16;
                    mesh.Positions.Add(new Point3D(p.X+x+w*0.5*Round(Math.Cos(v)*Math.Cos(u)),
                        y+h*0.5*Round(Math.Sin(v)),p.Y+z+d*0.5*Round(Math.Cos(v)*Math.Sin(u))));
                    if (i == 0 || j == 0) continue;
                    int a = j*33+i;
                    foreach (int k in new[] {a-34,a-1,a,a-34,a,a-33}) mesh.TriangleIndices.Add(k);
                }
            }
            var mat = MakeMat(color);
            _scene.Children.Add(new GeometryModel3D(mesh, mat) { BackMaterial = mat });
        }
        Cushion(0,0.21,0,1.44,0.22,0.78,baseColor);
        foreach (int sign in new[] {-1,1})
        {
            Cushion(sign*0.285,0.38,-0.09,0.565,0.14,0.60,pad);
            Cushion(sign*0.29,0.585,0.29,0.575,0.50,0.20,pad);
            Cushion(sign*0.655,0.435,0,0.16,0.36,0.77,baseColor);
            foreach (int side in new[] {-1,1})
                AddBox(new Point3D(p.X+sign*0.6,0.065,p.Y+side*0.31),0.09,0.13,0.09,0,Color.FromRgb(71,93,117));
        }
    }

    private void AddCabinet(RoomVertex pos, SpeakerChannelSpec ch, double yaw, bool active)
    {
        bool sub = ch.IsSubwoofer;
        double size = Math.Clamp((_room.SubwooferSizeInches * 3 + 10) / 100, 0.26, 0.68);
        double w = sub ? size : Math.Clamp(_room.SpeakerWidthCm / 100, 0.12, 0.85);
        double h = sub ? size : Math.Clamp(_room.SpeakerHeightCm / 100, 0.16, 1.55);
        double d = sub ? size : Math.Clamp(_room.SpeakerDepthCm / 100, 0.14, 0.85);
        double bottom = sub ? 0 : _room.EffectiveBaseHeightM();
        if (ch.IsHeight) { bottom = _room.RoomHeightM - 0.21; w = d = 0.22; h = 0.14; }
        double rad = yaw * Math.PI / 180;
        var forward = new Vector3D(Math.Sin(rad),0,Math.Cos(rad));
        Point3D P(double height, double front = 0) => new Point3D(pos.X,height,pos.Y) + forward*front;
        Color ink = Color.FromRgb(12,24,41);
        Color face = active ? Mint : sub ? Amber : Color.FromRgb(134,169,202);
        if (!ch.IsHeight && bottom > 0.05)
        {
            Axial(P(0),P(bottom),0.047,0.042,Color.FromRgb(86,116,146));
            AddBox(P(0.022),w*1.32,0.044,d,yaw,Color.FromRgb(63,86,114));
            AddBox(P(bottom-0.02),w,0.04,d,yaw,ink);
        }
        AddBox(P(bottom+h/2),w,h,d,yaw,active ? Color.FromRgb(20,147,160) : Color.FromRgb(53,77,104));
        AddBox(P(bottom+h/2,d/2),w*0.96,h*0.98,0.019,yaw,face);
        void Driver(double y,double radius)
        {
            var center = P(y,d/2+0.009);
            Axial(center,center+forward*0.013,radius,radius,ink);
            Axial(center+forward*0.014,center+forward*0.02,radius*0.76,radius*0.66,Color.FromRgb(62,84,108));
            Axial(center+forward*0.021,center+forward*0.036,radius*0.35,radius*0.25,ink);
        }
        Driver(bottom + h*(sub ? 0.5 : 0.35), Math.Min(w*0.41,h*(sub ? 0.41 : 0.30)));
        if (!sub) Driver(bottom+h*0.8,Math.Min(w*0.19,h*0.13));
    }
}

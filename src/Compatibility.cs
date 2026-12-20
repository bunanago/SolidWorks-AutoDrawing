using System;
using System.Globalization;
using SolidWorks.Interop.sldworks;

namespace SwDesk
{
    public static class Compatibility
    {
        public const int Minimum = 28;
        public static int Year(string revision) {
            int major;
            if(string.IsNullOrWhiteSpace(revision) ||
               !int.TryParse(revision.Split('.')[0],NumberStyles.None,CultureInfo.InvariantCulture,out major) ||
               major<Minimum || major>99)
                throw new InvalidOperationException("工作台需要 SOLIDWORKS 2020 或更高版本（64 位）。");
            return major+1992;
        }
        public static int Check(SldWorks app){
            if(app==null)throw new InvalidOperationException("尚未连接 SOLIDWORKS。请先打开本机 SW。");
            if(!System.Environment.Is64BitProcess)throw new InvalidOperationException("请使用 64 位版工作台。");
            int year=Year(app.RevisionNumber());
            int api=typeof(SldWorks).Assembly.GetName().Version.Major;
            if(api>year-1992)throw new InvalidOperationException("已连接 SW "+year+"，当前程序引用较新的接口库。请使用 SW 2020 兼容包。");
            return year;
        }
        public static string Summary(SldWorks app) {
            return "SW "+Check(app)+"  ·  "+app.RevisionNumber()+"  ·  API "+typeof(SldWorks).Assembly.GetName().Version;
        }
    }
}

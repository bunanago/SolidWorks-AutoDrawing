using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwDesk
{
    // Explicit UI action only. Never change the global lightweight preference,
    // switch configurations, save the assembly, or walk through component windows.
    public static class AssemblyResolver
    {
        public static void Resolve(SldWorks app,ModelDoc2 active,Action<string> log){
            Sw.Require(app!=null&&active!=null&&app.ActiveDoc==active,"请先激活装配体或其总图。");
            Sw.Require(active.GetType()==2||active.GetType()==3,"请先打开装配体或其总图。");
            var source=Workbench.Model(active);
            Sw.Require(source.GetType()==2&&!source.IsOpenedViewOnly(),"请先在本机正常打开所引用的装配体，退出大型设计审阅模式。");
            var assembly=(AssemblyDoc)source;
            var path=source.GetPathName();
            var config=Sw.Config(source);
            Sw.Require(!string.IsNullOrEmpty(path),"请先保存装配体再解析。");
            Sw.Require(source.GetActiveSketch2()==null,"请退出当前编辑命令后再解析。");
            bool hidden=!source.Visible,dirty=source.GetSaveFlag();
            int before=assembly.GetLightWeightComponentCount();
            var low=Capacity.Reason();
            if(low!=null)throw new InvalidOperationException(low);
            if(log==null)log=delegate{};
            try{
                // SW requires an assembly document window for ResolveAllLightWeightComponents.
                if(hidden)source.Visible=true;
                Sw.Activate(app,source);
                Sw.Require(Sw.Eq(path,source.GetPathName())&&Sw.Eq(config,Sw.Config(source)),"装配体或配置发生变化，已中止解析。");
                int count=assembly.GetLightWeightComponentCount();
                log("解析装配体 · 轻化组件 "+Math.Max(before,count)+" 个。");
                int status=assembly.ResolveAllLightWeightComponents(false);
                int left=assembly.GetLightWeightComponentCount();
                if(left!=0||status!=(int)swComponentResolveStatus_e.swResolveOk&&status!=(int)swComponentResolveStatus_e.swResolveNotPerformed)
                    throw new InvalidOperationException("SW 未完全解析组件，状态 "+status+"，剩余 "+left+"。请检查简化配置、丢失引用或受控文件权限。");
                Sw.Require(Sw.Eq(config,Sw.Config(source))&&Sw.Eq(path,source.GetPathName()),"解析后装配体或配置与原选择不一致，请核对。");
                log("轻化组件剩余 0 个。未保存装配体。");
            }finally{
                if(active!=source&&app.ActiveDoc==source)Sw.Activate(app,active);
                if(hidden&&app.ActiveDoc==active&&source.Visible){
                    if(!dirty&&source.GetSaveFlag())log("装配体已被 SW 标为更改，保留窗口以便检查，未自动保存。");
                    else source.Visible=false;
                }
            }
            Sw.Require(app.ActiveDoc==active,"当前文档已切换，请激活原文件再复查。");
        }
    }
}

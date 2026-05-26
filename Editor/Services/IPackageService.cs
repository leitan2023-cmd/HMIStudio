using HmiStudio.Data;

namespace HmiStudio.Ui.Services
{
    public interface IPackageService
    {
        /// <summary>检测当前渲染管线名称（保留原有能力）</summary>
        string DetectPipeline();

        /// <summary>检测 HMIRP 四包安装状态与版本</summary>
        HMIRPDependencyReport CheckHMIRPPackages();
    }
}

namespace ImagingFlow.Gateway.Core.Contracts;

/// <summary>导出清单与报告的 PHI 内容扫描器抽象。</summary>
public interface IPhiContentScanner
{
    IReadOnlyList<string> Scan(string contentName, string content);
}

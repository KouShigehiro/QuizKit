using TikuMaster.Core.Models;

namespace TikuMaster.Core.Ai;

/// <summary>判题提供方统一接口，新增模型服务只需实现该接口。</summary>
public interface IAiGradingProvider
{
    string ProviderId { get; }

    Task<AiGradingResult> GradeAsync(Question question, IReadOnlyList<string>? values, CancellationToken cancellationToken = default);
}

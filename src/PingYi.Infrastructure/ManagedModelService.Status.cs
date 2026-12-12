using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed record PassiveModelStatus(bool FilesPresent, bool Running, string ModelName,
    string RuntimeDescription, string? RunningBackend);

public sealed partial class ManagedModelService
{
    public (bool FilesPresent, bool Partial) InspectModelFiles(ManagedMultimodalModel model)
    {
        var directory = GetModelDirectory(model);
        var files = new[] { model.ModelFile, model.ProjectorFile };
        return (files.All(file =>
        {
            var info = new FileInfo(Path.Combine(directory, file.FileName));
            return info.Exists && info.Length == file.Size;
        }), files.Any(file => File.Exists(Path.Combine(directory, file.FileName + ".partial"))));
    }

    /// <summary>Read metadata only. Never download, hash GiB of weights, start or stop a server.</summary>
    public PassiveModelStatus InspectForStatus(AppSettings settings)
    {
        ManagedMultimodalModels.TryGet(settings.ManagedModelPackageId, out var model);
        var filesPresent = false;
        if (model is not null)
        {
            try
            {
                filesPresent = InspectModelFiles(model).FilesPresent;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        var running = false;
        try { running = _ownedProcess is { HasExited: false } && _runningModelId == model?.Id && _runningBackendId is not null; }
        catch (Exception error) when (error is InvalidOperationException) { }
        return new(filesPresent, running, model?.DisplayName ?? settings.CustomTranslationModel,
            running ? CurrentRuntimeDescription : "", running ? _runningBackendId : null);
    }
}

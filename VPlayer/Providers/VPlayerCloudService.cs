
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Logger;
using PCloudClient;
using VCore.Standard;
using VCore.WPF;
using VCore.WPF.Interfaces.Managers;
using VCore.WPF.ViewModels.Prompt;
using VCore.WPF.ViewModels.WindowsFiles;
using VPLayer.Domain;
using VPlayer.PCloud;
using VPlayer.PCloud.Views;

namespace VPlayer.Providers
{
  public class VPlayerCloudService : PCloudService, IVPlayerCloudService
  {
    public VPlayerCloudService(string filePath, ILogger logger, IWindowManager windowManager) : base(filePath, logger)
    {
      if (windowManager == null) throw new ArgumentNullException(nameof(windowManager));

      LoginCodeProvider = email => RequestLoginCode(windowManager, email);
    }

    private static async Task<string> RequestLoginCode(IWindowManager windowManager, string email)
    {
      if (VSynchronizationContext.UIDispatcher == null)
        return null;

      string code = null;

      await VSynchronizationContext.InvokeOnDispatcherAsync(() =>
      {
        var viewModel = new PCloudLoginCodePromptViewModel(email);

        if (windowManager.ShowQuestionPrompt<PCloudLoginCodePrompt, PCloudLoginCodePromptViewModel>(viewModel) == PromptResult.Ok)
          code = viewModel.Code;
      });

      return code;
    }

    public AsyncProcess<IEnumerable<FileInfo>> GetItemSources(IEnumerable<FileInfo> fileInfos)
    {
      var process = new AsyncProcess<IEnumerable<FileInfo>>();
      var list = fileInfos.ToList();
      var linksProcess = GetFileLinks(list.Select(x => long.Parse(x.Indentificator)));

      process.InternalProcessesCount = linksProcess.InternalProcessesCount;

      process.Process = Task.Run(async () =>
      {
        linksProcess.OnInternalProcessedCountChanged.Subscribe((x) =>
        {
          process.ProcessedCount = x;
        });

        var links = await linksProcess.Process;

        foreach (var item in links)
        {
          var info = list.Single(x => x.Indentificator == item.Key.ToString());

          info.Source = item.Value.Link;
        }

        return list.AsEnumerable();
      });

      return process;
    }
  }
}
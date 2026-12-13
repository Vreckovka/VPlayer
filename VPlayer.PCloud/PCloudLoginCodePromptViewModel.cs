using VCore.WPF.Prompts;

namespace VPlayer.PCloud
{
  /// <summary>Asks for the "Verify login attempt" code pCloud e-mails when it does not recognize a login.</summary>
  public class PCloudLoginCodePromptViewModel : BasePromptViewModel
  {
    public PCloudLoginCodePromptViewModel(string email)
    {
      Message = $"pCloud sent a login verification code to {email}. Enter it to connect VPlayer.";
      CanExecuteOkCommand = () => !string.IsNullOrWhiteSpace(Code);
    }

    public string Message { get; }

    #region Code

    private string code;

    public string Code
    {
      get { return code; }
      set
      {
        if (value != code)
        {
          code = value;
          okCommand.RaiseCanExecuteChanged();
          RaisePropertyChanged();
        }
      }
    }

    #endregion
  }
}

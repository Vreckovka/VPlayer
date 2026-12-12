using System;
using System.IO;
using Microsoft.EntityFrameworkCore;
using VPlayer.AudioStorage.AudioDatabase;
using Xunit;

namespace VPlayer.Tests
{
  [Collection("UI synchronization")]
  public class BenchmarkIsolationTests
  {
    [Fact]
    public void BenchmarkProfileUsesItsOwnDatabasePath()
    {
      var prior=Environment.GetEnvironmentVariable(AudioDatabaseContext.BenchmarkDirectoryVariable);
      var root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"VPlayerProfile-"+Guid.NewGuid()));
      try
      {
        Environment.SetEnvironmentVariable(AudioDatabaseContext.BenchmarkDirectoryVariable,root);
        using var context=new AudioDatabaseContext();
        Assert.Equal(Path.Combine(root,AudioDatabaseContext.DatabaseFileName),context.Database.GetDbConnection().DataSource);
        Assert.False(File.Exists(Path.Combine(root,AudioDatabaseContext.DatabaseFileName)));
      }
      finally
      {
        Environment.SetEnvironmentVariable(AudioDatabaseContext.BenchmarkDirectoryVariable,prior);
        if(!root.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        if(Directory.Exists(root)) Directory.Delete(root,true);
      }
    }
  }
}

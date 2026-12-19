using Octgn.DataNew;
using Octgn.Launchers;
using Octgn.Windows;
using System;
using System.Threading.Tasks;

namespace Octgn.Loaders
{
    public class EnvironmentLoader : ILoader
    {
        private readonly log4net.ILog Log
            = log4net.LogManager.GetLogger(typeof(EnvironmentLoader));

        public string Name { get; } = "Environment";

        public Task Load(ILoadingView view) {
            return Task.Run(LoadSync);
        }

        private void LoadSync() {
            Log.Info("Getting Launcher");

            Program.Launcher = CommandLineHandler.Instance.HandleArguments(
                Environment.GetCommandLineArgs());

            if (Program.Launcher == null) {
                Log.Warn($"no launcher from command line args");

                return;
            }

            Program.DeveloperMode = CommandLineHandler.Instance.DevMode;

            KeepGameDataLoaded();
        }

        /// <summary>
        /// A table loads its game's definition, scripts and card data once and goes on using
        /// what it loaded, so nothing that happens to the files afterwards reaches a game in
        /// progress. Developer mode is the exception: there a changed file is read again, so
        /// that a game developer can edit a game while it runs. The deck editor is left as it
        /// was too, so that it goes on picking up games and sets installed while it is open.
        /// </summary>
        private void KeepGameDataLoaded() {
            if (Program.DeveloperMode) return;
            if (Program.Launcher is DeckEditorLauncher) return;

            if (DbContext.Get() is IDbContextCaching database) {
                database.KeepLoadedData();

                Log.Info("Game data is loaded once and kept in memory");
            }
        }
    }
}

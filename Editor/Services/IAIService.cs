using System.Collections.Generic;
using HmiStudio.Data;

namespace HmiStudio.Ui.Services
{
    public interface IAIService
    {
        string ExecuteCommand(string command, WorkspaceState state);
        List<string> GetAutocomplete(string partial);
    }
}

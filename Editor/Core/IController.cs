using System;

namespace HmiStudio.Core
{
    public interface IController : IDisposable
    {
        void Initialize();
    }
}

using System.Threading.Tasks;
using MuAuto.Models;

namespace MuAuto.Services;

public interface IConfigService
{
    string ConfigFilePath { get; }
    AppConfig Load();
    Task SaveAsync(AppConfig config);
}

namespace Navex.Core.Build.Abstractions;

public interface IBuildProgressReporter
{
    void Report
    (
        double progress
    );
}

namespace ticketing_platform.Services.Storage;

public static class FileStorageServiceCollectionExtensions
{
    /// <summary>
    /// Registers the uploads on the S3-compatible bucket of the <c>Storage</c> section (Cloudflare R2):
    /// <see cref="IUploadService"/> for the upload URLs, and <see cref="IFileAttacher"/> and <see cref="IFileUrls"/>
    /// for the resources that keep files. Nothing is checked at startup and the S3 client is created on first use:
    /// without the section only the uploads fail (<c>503 FileStorageNotConfigured</c>).
    /// </summary>
    public static IServiceCollection AddFileStorage(this IServiceCollection services)
    {
        services.AddOptions<FileStorageSettings>().BindConfiguration(FileStorageSettings.SectionName);

        services.AddSingleton<IFileStorage, S3FileStorage>();
        services.AddSingleton<IFileUrls, PublicFileUrls>();
        services.AddScoped<IUploadService, UploadService>();
        services.AddScoped<IFileAttacher, FileAttacher>();

        return services;
    }
}

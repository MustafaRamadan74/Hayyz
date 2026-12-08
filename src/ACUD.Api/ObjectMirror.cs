using System.Net;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace ACUD.Api;

public sealed class ObjectMirror : IDisposable
{
    private readonly Dictionary<string, Target> targets;

    public ObjectMirror(IConfiguration configuration)
    {
        targets = configuration.GetSection("ACUD:Storage:ObjectRoots").GetChildren().ToDictionary(root => root.Key, root =>
        {
            var serviceUrl = Required(root, "Endpoint");
            if (!Uri.TryCreate(serviceUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("The object mirror endpoint must use HTTPS.");
            var client = new AmazonS3Client(
                new BasicAWSCredentials(Required(root, "AccessKey"), Required(root, "SecretKey")), new AmazonS3Config
                {
                    ServiceURL = url.AbsoluteUri,
                    AuthenticationRegion = Required(root, "Region"),
                    ForcePathStyle = true,
                    MaxErrorRetry = 1
                });
            return new Target(client, Required(root, "Bucket"));
        });
    }

    public IEnumerable<string> RootIds => targets.Keys;

    public async Task<string> CopyAsync(string root, string path, byte[] content, byte[] expected,
        bool reconciling, CancellationToken token)
    {
        var target = targets[root];
        var present = await VerifyAsync(target, path, content.Length, expected, token);
        if (present is bool match) return match ? "Verified" : reconciling ? "Changed" : "Conflict";
        if (reconciling) return "Missing";

        using var bytes = new MemoryStream(content, writable: false);
        try
        {
            await target.Client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = target.Bucket,
                Key = path,
                InputStream = bytes,
                IfNoneMatch = "*"
            }, token);
        }
        catch (AmazonS3Exception error) when (error.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
        {
            // Another worker or an earlier attempt may have committed the same object.
        }

        return await VerifyAsync(target, path, content.Length, expected, token) switch
        {
            true => "Verified",
            false => "Conflict",
            null => throw new IOException("The object could not be read after conditional creation.")
        };
    }

    private static async Task<bool?> VerifyAsync(Target target, string path, int size, byte[] expected, CancellationToken token)
    {
        try
        {
            using var response = await target.Client.GetObjectAsync(target.Bucket, path, token);
            return response.ContentLength == size && CryptographicOperations.FixedTimeEquals(
                await SHA256.HashDataAsync(response.ResponseStream, token), expected);
        }
        catch (AmazonS3Exception error) when (error.ErrorCode == "NoSuchKey")
        {
            return null;
        }
    }

    private static string Required(IConfigurationSection root, string name) =>
        root[name] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Configure object mirror {name}.");

    public void Dispose()
    {
        foreach (var target in targets.Values) target.Client.Dispose();
    }

    private sealed record Target(AmazonS3Client Client, string Bucket);
}

using CanliSkor.Api.Security;
using CanliSkor.Core.Security;
using Microsoft.AspNetCore.Http;

namespace CanliSkor.Api.Tests;

public class CsrfProtectionTests
{
    private readonly DefaultHttpContext _context = new();
    private readonly string _token = OpaqueToken.Create();

    [Fact]
    public void A_request_without_a_session_needs_no_token() => Assert.True(CsrfProtection.IsAllowed(_context));

    [Fact]
    public void One_with_a_session_needs_that_sessions_token()
    {
        _context.Features.Set(new CsrfSession(OpaqueToken.Hash(_token)));
        Assert.False(CsrfProtection.IsAllowed(_context));

        _context.Request.Headers[CsrfProtection.Header] = OpaqueToken.Create();
        Assert.False(CsrfProtection.IsAllowed(_context));

        _context.Request.Headers[CsrfProtection.Header] = new[] { _token, _token };
        Assert.False(CsrfProtection.IsAllowed(_context));

        _context.Request.Headers[CsrfProtection.Header] = _token;
        Assert.True(CsrfProtection.IsAllowed(_context));
    }
}

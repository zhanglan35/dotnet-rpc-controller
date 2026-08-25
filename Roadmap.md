# Roadmap

## P0: Fix Async Method Block Issue

``` C#
xxxx.GetAwater().GetResult()
```


## P1: Support Cancellation chain in Controller


``` C#
public interface IFooController : IRpcController
{
    Task<string> CallAsync(CancellationToken token)
}
```

### P2: Conflict of MethodataToken in different AppDomain

``` C#
MethodDict = Methods.ToDictionary(x => x.MethodInfo.MetadataToken);
```

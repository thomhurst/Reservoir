---
title: Design notes
description: How Reservoir handles storage, contention, policies, and lifecycle races.
---

# Design notes

Reservoir optimizes for a narrow job: short, frequent ownership transfers of reusable reference objects inside one application.

## Storage and contention

Small pools retain up to 64 objects. On 64-bit runtimes, their array slots sit one 64-byte cache line apart, starting one line past the array header so no slot shares a line with the array length. Each thread has a preferred slot. `Rent()` tries that slot with an atomic exchange, then scans the other slots on a miss.

Larger pools divide the retention limit among at most 32 stripes. Each stripe reserves one slot (`FastItem`) for direct reuse. Its ring can hold the rest of the stripe's share. For example, a stripe with capacity eight can retain one object in `FastItem` and seven in the ring.

Both `Return(item)` and `Rent()` try the direct slot first on each stripe, then fall back to that stripe's ring. Suppose a thread returns an object to its empty preferred stripe and immediately rents again without contention. The return atomically stores the object in `FastItem`. The rent atomically clears the slot and takes the same object. Neither operation touches the ring.

The thread's stable ordinal determines its preferred stripe. Both operations start there. If the preferred stripe cannot accept a return, the thread scans forward through the other stripes, wrapping at the end. On a rent miss, the thread checks a separate hint. This is the index of the last remote stripe that supplied an object to this thread for the same object type. The thread tries that stripe if the index is valid for this pool and differs from the preferred stripe. If that fails or there is no usable hint, the scan starts just after the preferred stripe and wraps around. It can revisit the hinted stripe. A successful rent scan updates the hint without changing the preferred stripe.

Each ring supports multiple producers and consumers. A push or pop claims a cell with a compare-and-swap on the tail or head. Sequence numbers distinguish successive uses of each cell and prevent ABA. A thread that finds a claimed cell waits for its owner to publish or release it. Padding on both sides of each stripe keeps neighbouring objects off its cache lines. Since the runtime ignores `StructLayout` sizes on classes that hold references, the padding comes from an explicit-layout base class and a trailing pad field on the allocated subclass.

The pool preallocates storage. There is no global lock or separate node allocation per return. Thread affinity and rent hints store only numbers, never pooled objects. The thread-local ownership record that scoped leases use to reject stale copies also holds no pooled object. The retention limit applies only to idle objects. During a burst, the pool can create more objects to serve active rentals.

## Why struct policies

`ObjectPool<T,TPolicy>` constrains `TPolicy` to `struct, IPooledObjectPolicy<T>`. That avoids storing a separate interface object and exposes a concrete policy type to generic specialization and inlining. It also makes thread safety visible: any mutable policy state is shared across concurrent calls inside the pool and must synchronize itself.

`ObjectPool<T>` remains available for factories and runtime-selected interface policies where convenience matters more than specialization.

## Lifecycle races

`Dispose()` marks the pool closed before draining retained slots. A concurrent renter that observes disposal destroys any item it removed and throws. A concurrent return either sees closure immediately or stores then rechecks and participates in clearing. Outstanding rentals are destroyed when eventually returned.

## Compared with other pools

| | Reservoir | `Microsoft.Extensions.ObjectPool` | `ArrayPool<T>` |
| --- | --- | --- | --- |
| Pooled value | Any reference type | Any reference type | Arrays only |
| Distribution | Runtime assembly dependency | Runtime assembly dependency | .NET runtime |
| Retention | Bounded retained object count | Bounded retained object count | Implementation-managed buckets |
| Reset policy | Struct or interface policy; may reject | Policy return decision | Caller clears optionally |
| Scoped lease | Stack-only `PooledLease` | Not built in | Not built in |

Choose `ArrayPool<T>` for raw arrays and established bucketed array reuse. Choose
`Microsoft.Extensions.ObjectPool` for Microsoft Extensions integration. Choose Reservoir when
struct-policy specialization, bounded shared custom-object retention, capacity-aware storage, and
scoped leases match the application.

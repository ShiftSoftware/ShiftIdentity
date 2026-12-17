using ShiftIdentity.Auth.Sample.Data;
using ShiftIdentity.Auth.Sample.Endpoints;
using ShiftMapper;

namespace ShiftIdentity.Auth.Sample.Mappers;

/// <summary>
/// The sample's one mapper class: only the pairs whose fields do not simply go by name. A map written here replaces the
/// automatic one for its pair, and every other pair stays automatic. Nothing registers the class.
/// </summary>
public class CustomerMapper : ShiftMapperBase
{
    public CustomerMapper()
    {
        // City and PreferredLanguage still go by name. The package keeps its own fields to itself in this map too.
        CreateMap<Customer, CustomerProfile>()
            .ForMember(x => x.MemberSince, x => x.MapFrom(c => c.CreateDate));
    }
}

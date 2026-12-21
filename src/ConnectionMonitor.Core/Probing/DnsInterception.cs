namespace ConnectionMonitor.Core.Probing;

/// <summary>Verifica di un resolver DNS configurato: le risposte arrivano davvero da lui?</summary>
/// <param name="AnswerHop">Il TTL minimo con cui una query DNS riceve risposta (null = mai).</param>
/// <param name="PathHops">A quanti salti si trova il resolver secondo il traceroute ICMP (null = non raggiunto).</param>
/// <param name="InterceptorAddress">Il nodo del traceroute al salto <see cref="AnswerHop"/>, se intercettato.</param>
public sealed record DnsResolverCheck(
    string TargetName, string Resolver, int? AnswerHop, int? PathHops, bool Intercepted, string? InterceptorAddress)
{
    /// <summary>
    /// Margine di salti: percorsi ICMP e UDP possono differire di un nodo (bilanciamento del traffico),
    /// mentre un intercettatore vero (router, provider) risponde molti salti prima del resolver.
    /// </summary>
    public const int HopMargin = 2;

    /// <summary>
    /// Intercettato se la risposta arriva almeno <see cref="HopMargin"/> salti prima di dove si trova il resolver.
    /// Se una delle due misure manca non si può dire: si considera non intercettato.
    /// </summary>
    public static bool IsIntercepted(int? answerHop, int? pathHops) =>
        answerHop is { } answer && pathHops is { } path && answer <= path - HopMargin;
}

/// <summary>Risultato del controllo periodico del DNS.</summary>
/// <param name="BogonRedirected">
/// Una query verso un indirizzo dove non esiste alcun server DNS (192.0.2.1, riservato alla documentazione) ha
/// ricevuto risposta: qualcuno lungo la strada devia il traffico DNS. Non vuol dire che lo faccia anche per i
/// resolver configurati: per quello vedi <see cref="Resolvers"/>.
/// </param>
/// <param name="BogonResolver">L'indirizzo con cui il resolver che ha davvero risposto esce su Internet.</param>
public sealed record DnsInterceptionReport(
    DateTimeOffset CheckedAt,
    bool BogonRedirected,
    int? BogonAnswerHop,
    string? BogonResolver,
    IReadOnlyList<DnsResolverCheck> Resolvers)
{
    public bool AnyResolverIntercepted => Resolvers.Any(r => r.Intercepted);
}

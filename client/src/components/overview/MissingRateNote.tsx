import type { DecisionOverdraftCost } from '../../api/overview'
import { SettingsLink } from '../SettingsLink'

/** Juros sem estimativa: diz o que falta e leva ao lugar onde a taxa é definida (FINUX-60). */
export const MissingRateNote = ({ cost }: { cost: DecisionOverdraftCost }) =>
  <>Para estimar, <SettingsLink>cadastre em Configurações</SettingsLink> a taxa e o dia do débito dos juros ({cost.accountsWithoutRate.join(', ')}).</>
